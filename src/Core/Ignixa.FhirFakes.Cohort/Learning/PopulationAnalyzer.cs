// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Learns <c>population</c> from Patient resources and the stay census: <c>birthYear</c> and
/// <c>ageAtFirstAdmission</c> (fractional years, read back exactly as the skeleton sampler writes them),
/// <c>gender</c> (categorical over all four FHIR administrative genders, unobserved or suppressed ones weighted 0) and
/// <c>deceasedShare</c>. Not thread-safe.
/// </summary>
/// <remarks>
/// <para>Only admitted patients are learned from: those with a Patient resource and at least one hospital stay in the
/// census, because the engine generates no other kind. <c>support.population.patientsWithoutStays</c> counts the
/// Patients left out.</para>
/// <para>A <c>birthDate</c> becomes the middle of its day (or month, or year, at coarser precision) as a fractional
/// year: the whole part is the year, the fraction the elapsed share of that year's length. A patient's first admission
/// is the arrival of their earliest stay (<see cref="CensusStay.Arrival"/>); patients with an untimed stay or no
/// <c>birthDate</c> add no age, and an arrival before birth counts as age 0.</para>
/// <para>Memory: one entry per distinct Patient (about 40 bytes). A Patient repeated under one id merges
/// order-independently: earliest birth, the ordinal-first gender, deceased if any copy is.</para>
/// </remarks>
internal sealed class PopulationAnalyzer(StayCensus census) : IModelSectionAnalyzer
{
    private const int YearDecimals = 2;
    private const double MaxAgeYears = 150;
    private const byte NoGender = byte.MaxValue;

    // The FHIR administrative genders, ordinal-sorted; a patient's gender is stored as its index.
    private static readonly string[] Genders = ["female", "male", "other", "unknown"];

    private readonly SectionSupport _support = new();
    private readonly Dictionary<ulong, PatientEntry> _patients = [];

    public string Section => "population";

    public void Observe(ResourceKind kind, JsonElement resource)
    {
        if (kind != ResourceKind.Patient)
        {
            return;
        }

        var entry = new PatientEntry(BirthYearOf(resource), GenderOf(resource), IsDeceased(resource));
        _support.Count(resource);
        if (!PatientKeys.TryGet(resource, out ulong patient))
        {
            return;
        }

        _patients[patient] = _patients.TryGetValue(patient, out PatientEntry existing)
            ? new PatientEntry(Earliest(existing.BirthYear, entry.BirthYear), Math.Min(existing.Gender, entry.Gender), existing.Deceased || entry.Deceased)
            : entry;
    }

    public void Complete(JsonObject modelOut, LearnOptions options)
    {
        var cells = new SectionCells(options);
        QuantileSketch birthYears = cells.NewSketch();
        QuantileSketch ages = cells.NewSketch();
        var genders = new CategoryTally();
        int admitted = 0;
        int deceased = 0;
        foreach (ReadOnlyMemory<CensusStay> stays in census.Patients)
        {
            ReadOnlySpan<CensusStay> span = stays.Span;
            if (!_patients.TryGetValue(span[0].Patient, out PatientEntry entry))
            {
                continue;
            }

            admitted++;
            deceased += entry.Deceased ? 1 : 0;
            if (entry.Gender != NoGender)
            {
                genders.Observe(Genders[entry.Gender]);
                genders.EndPatient();
            }

            if (entry.BirthYear is not { } birthYear)
            {
                continue;
            }

            ulong patient = span[0].Patient;
            birthYears.Add(birthYear, patient);
            bool timed = true;
            foreach (CensusStay stay in span)
            {
                timed &= stay.Timed;
            }

            if (timed)
            {
                ages.Add(Math.Clamp(FractionalYear(span[0].Arrival) - birthYear, 0, MaxAgeYears), patient);
            }
        }

        // One birth year and at most one age per patient, so their values are their patients.
        var cellSupport = new CellSupport();
        if (cells.Quantiles("birthYear", birthYears, (int)birthYears.Count, YearDecimals))
        {
            cellSupport.Add(CellSupport.PathOf(Section, "birthYear"), birthYears.Count, birthYears.Count);
        }

        if (cells.Quantiles("ageAtFirstAdmission", ages, (int)ages.Count, YearDecimals))
        {
            cellSupport.Add(CellSupport.PathOf(Section, "ageAtFirstAdmission"), ages.Count, ages.Count);
        }

        if (cells.Categorical("gender", Genders, genders) is var observed and > 0)
        {
            cellSupport.Add(CellSupport.PathOf(Section, "gender"), genders.Patients, observed);
        }

        if (cells.Share("deceasedShare", deceased, admitted, admitted, deceased, admitted - deceased))
        {
            cellSupport.Add(CellSupport.PathOf(Section, "deceasedShare"), admitted, admitted);
        }

        if (cells.Section.Count > 0)
        {
            modelOut[Section] = cells.Section;
        }

        _support.Write(modelOut, Section, cells.SuppressedCells);
        cellSupport.Write(modelOut, Section);
        modelOut[SectionSupport.SupportProperty]![Section]!["patientsWithoutStays"] = _patients.Count - admitted;
    }

    // Epoch seconds as a fractional calendar year: the inverse of the skeleton sampler's conversion.
    private static double FractionalYear(long epochSeconds)
    {
        (long day, int secondOfDay) = CivilCalendar.SplitEpochSeconds(epochSeconds);
        long year = CivilCalendar.CivilFromDays(day).Year;
        return FractionalYear(year, day - CivilCalendar.DaysFromCivil(year, 1, 1) + (secondOfDay / (double)CivilCalendar.SecondsPerDay));
    }

    private static double FractionalYear(long year, double dayOfYear)
    {
        long daysInYear = CivilCalendar.DaysFromCivil(year + 1, 1, 1) - CivilCalendar.DaysFromCivil(year, 1, 1);
        return year + (dayOfYear / daysInYear);
    }

    private static double? BirthYearOf(JsonElement resource)
    {
        if (!resource.TryGetProperty("birthDate", out JsonElement value))
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String || !FhirDateTime.TryParse(value.GetString(), out FhirDateTime date) || date.EpochSeconds is not null)
        {
            throw new InvalidDataException("The Patient's birthDate is not a FHIR date.");
        }

        long yearStart = CivilCalendar.DaysFromCivil(date.Year, 1, 1);
        return (date.Month, date.Day) switch
        {
            (0, _) => date.Year + 0.5,
            (_, 0) => FractionalYear(date.Year, MidMonth(date.Year, date.Month) - yearStart),
            _ => FractionalYear(date.Year, CivilCalendar.DaysFromCivil(date.Year, date.Month, date.Day) - yearStart + 0.5),
        };
    }

    private static double MidMonth(long year, int month)
    {
        long first = CivilCalendar.DaysFromCivil(year, month, 1);
        long next = month == 12 ? CivilCalendar.DaysFromCivil(year + 1, 1, 1) : CivilCalendar.DaysFromCivil(year, month + 1, 1);
        return (first + next) / 2.0;
    }

    private static byte GenderOf(JsonElement resource)
    {
        if (!resource.TryGetProperty("gender", out JsonElement value))
        {
            return NoGender;
        }

        for (int i = 0; i < Genders.Length; i++)
        {
            if (value.ValueKind == JsonValueKind.String && value.ValueEquals(Genders[i]))
            {
                return (byte)i;
            }
        }

        throw new InvalidDataException("The Patient's gender is not a FHIR administrative gender code.");
    }

    private static bool IsDeceased(JsonElement resource)
    {
        if (resource.TryGetProperty("deceasedDateTime", out JsonElement dateTime))
        {
            return dateTime.ValueKind == JsonValueKind.String && FhirDateTime.TryParse(dateTime.GetString(), out _)
                ? true
                : throw new InvalidDataException("The Patient's deceasedDateTime is not a FHIR dateTime.");
        }

        if (!resource.TryGetProperty("deceasedBoolean", out JsonElement flag))
        {
            return false;
        }

        return flag.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new InvalidDataException("The Patient's deceasedBoolean is not a boolean."),
        };
    }

    private static double? Earliest(double? first, double? second) => (first, second) switch
    {
        ({ } a, { } b) => Math.Min(a, b),
        _ => first ?? second,
    };

    private readonly record struct PatientEntry(double? BirthYear, byte Gender, bool Deceased);
}
