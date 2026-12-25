// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// The learner's shared view of hospital stays: assembles each <see cref="ResourceKind.HospitalEncounter"/> with the
/// <see cref="ResourceKind.EdEncounter"/>s and <see cref="ResourceKind.IcuEncounter"/>s that are <c>partOf</c> it, from
/// encounters arriving in any order across any files. <see cref="ModelLearner"/> feeds it every resolved record before
/// the analyzers; analyzers read it only in <see cref="IModelSectionAnalyzer.Complete"/>, so no analyzer reads another's
/// output and the linkage is paid for once. Not thread-safe.
/// </summary>
/// <remarks>
/// <para>Memory: one dictionary entry per encounter (about 64 bytes: a 64-bit id hash, the kind, the patient key, the two
/// instants and the <c>partOf</c> hash), never per record of other kinds; once sealed, one <see cref="CensusStay"/> per
/// stay and one <see cref="CensusSegment"/> per linked ED or ICU encounter instead.
/// Ids are kept only as hashes (collisions are as unlikely as for <see cref="PatientKeys"/>).</para>
/// <para>An encounter's period is an instant pair when both <c>period.start</c> and <c>period.end</c> are dateTimes
/// with a time; an absent period or a date-only value leaves it untimed: it still counts as a stay or a link, but adds
/// no duration. An untimed ED visit hides the stay's arrival (<see cref="CensusStay.Timed"/>) but not its known length
/// (<see cref="CensusStay.HospitalTimed"/>). An ED or ICU encounter is linked when its <c>partOf</c> names a hospital encounter of the same patient;
/// any other is counted in <see cref="UnlinkedEncounters"/> and otherwise ignored. A repeated encounter id merges
/// order-independently (earliest start, latest end, timed only if every copy is).</para>
/// <para>Every result is a function of the multiset of encounters: stays are sorted by (patient, arrival, admission,
/// discharge, encounter key).</para>
/// </remarks>
internal sealed class StayCensus
{
    private const string EncounterType = "Encounter";
    private const ulong EncounterSeed = 0x656E_636F_756E_7465; // "encounte"

    private readonly Dictionary<ulong, Entry> _encounters = [];
    private long _timedValues;
    private long _offsetMismatches;
    private Assembled? _assembled;

    /// <summary>
    /// The LOS bins learned sections are written with: the default model's partition (short below 2 days, medium below
    /// 7, long open-ended), fixed rather than learned so learned volumes (keyed by bin) stay compatible with the default
    /// model's and with each other's.
    /// </summary>
    public static IReadOnlyDictionary<string, LosBin> LosBins { get; } = new SortedDictionary<string, LosBin>(StringComparer.Ordinal)
    {
        ["long"] = new LosBin { UpperDays = null },
        ["medium"] = new LosBin { UpperDays = 7 },
        ["short"] = new LosBin { UpperDays = 2 },
    };

    /// <summary>Each patient's stays (patients with at least one), in timeline order; ordered by patient key.</summary>
    public IReadOnlyList<ReadOnlyMemory<CensusStay>> Patients => Assemble().Patients;

    /// <summary>Every ED visit and ICU stay linked to a hospital stay of its patient, ordered by encounter key.</summary>
    public IReadOnlyList<CensusSegment> Segments => Assemble().Segments;

    /// <summary>
    /// The length in fractional days of every timed, linked ICU stay, with its patient and whether it fills its hospital stay,
    /// whose end then cut it; ordered.
    /// </summary>
    public IReadOnlyList<(ulong Patient, double Days, bool FillsStay)> IcuStays => Assemble().IcuStays;

    /// <summary>The discharge of the timed hospital stay with key <paramref name="encounter"/>, in epoch seconds; null for none.</summary>
    public long? DischargeOf(ulong encounter) => Assemble().Discharges.TryGetValue(encounter, out long discharge) ? discharge : null;

    /// <summary>ED and ICU encounters whose <c>partOf</c> names no hospital stay of their patient, and encounters of no patient.</summary>
    public long UnlinkedEncounters => Assemble().Unlinked;

    /// <summary>Stays that are not <see cref="CensusStay.Timed"/>: their hospital period or a linked ED visit is untimed.</summary>
    public long UntimedStays => Assemble().Untimed;

    /// <summary>Encounter <c>period.start</c> and <c>period.end</c> values written as instants.</summary>
    public long TimedValues => _timedValues;

    /// <summary>Instants among <see cref="TimedValues"/> whose written offset is not the <see cref="UsEasternTime"/> offset at that instant.</summary>
    public long OffsetMismatches => _offsetMismatches;

    /// <summary>
    /// The key of the encounter with logical id <paramref name="id"/>, as <see cref="CensusStay.Encounter"/> carries it,
    /// so an analyzer can join its own per-encounter observations to the census's stays.
    /// </summary>
    public static ulong EncounterKey(string id) => StableHash.Hash64(id, EncounterSeed);

    /// <summary>Observes one resolved record; ignores every kind but the three encounter kinds.</summary>
    /// <exception cref="InvalidDataException">An encounter has no id, a period value that is not a FHIR dateTime, a
    /// period ending before it starts, or an id another kind or patient also uses. Nothing is recorded.</exception>
    /// <exception cref="InvalidOperationException">The census has been read.</exception>
    public void Observe(ResourceKind kind, JsonElement resource)
    {
        if (kind is not (ResourceKind.HospitalEncounter or ResourceKind.EdEncounter or ResourceKind.IcuEncounter))
        {
            return;
        }

        if (_assembled is not null)
        {
            throw new InvalidOperationException("The stay census has been read; it observes no more records.");
        }

        string id = FhirReference.StringProperty(resource, "id") is { Length: > 0 } value
            ? value
            : throw new InvalidDataException("The Encounter has no id.");
        FhirDateTime? start = PeriodValue(resource, "start");
        FhirDateTime? end = PeriodValue(resource, "end");
        bool timed = start?.EpochSeconds is not null && end?.EpochSeconds is not null;
        if (timed && end!.Value.EpochSeconds < start!.Value.EpochSeconds)
        {
            throw new InvalidDataException("The Encounter's period.end precedes its period.start.");
        }

        ulong key = EncounterKey(id);
        ulong partOf = kind == ResourceKind.HospitalEncounter ? 0 : PartOfKey(resource);
        var entry = new Entry(
            kind,
            PatientKeys.TryGet(resource, out ulong patient) ? patient : 0,
            timed ? start!.Value.EpochSeconds!.Value : 0,
            timed ? end!.Value.EpochSeconds!.Value : 0,
            timed,
            partOf);
        if (_encounters.TryGetValue(key, out Entry existing))
        {
            entry = Merge(existing, entry);
        }

        _encounters[key] = entry;
        CountOffset(start);
        CountOffset(end);
    }

    private static Entry Merge(Entry existing, Entry entry)
    {
        if (existing.Kind != entry.Kind || existing.Patient != entry.Patient)
        {
            throw new InvalidDataException("Two encounters share an id but differ in kind or patient.");
        }

        bool timed = existing.Timed && entry.Timed;
        return new Entry(
            entry.Kind,
            entry.Patient,
            timed ? Math.Min(existing.Start, entry.Start) : 0,
            timed ? Math.Max(existing.End, entry.End) : 0,
            timed,
            Math.Max(existing.PartOf, entry.PartOf));
    }

    private static FhirDateTime? PeriodValue(JsonElement resource, string property)
    {
        if (!resource.TryGetProperty("period", out JsonElement period) || period.ValueKind != JsonValueKind.Object
            || !period.TryGetProperty(property, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String && FhirDateTime.TryParse(value.GetString(), out FhirDateTime parsed)
            ? parsed
            : throw new InvalidDataException($"The Encounter's period.{property} is not a FHIR dateTime.");
    }

    private static ulong PartOfKey(JsonElement resource) =>
        FhirReference.IdOf(resource, "partOf", EncounterType) is { Length: > 0 } id ? EncounterKey(id) : 0;

    private void CountOffset(FhirDateTime? value)
    {
        if (value?.EpochSeconds is { } epochSeconds)
        {
            _timedValues++;
            if (value.Value.OffsetMinutes != UsEasternTime.OffsetMinutes(epochSeconds))
            {
                _offsetMismatches++;
            }
        }
    }

    private Assembled Assemble()
    {
        if (_assembled is not null)
        {
            return _assembled;
        }

        long unlinked = 0;
        List<CensusStay> stays = [];
        Dictionary<ulong, int> stayIndex = [];
        foreach ((ulong key, Entry entry) in _encounters)
        {
            if (entry.Kind != ResourceKind.HospitalEncounter)
            {
                continue;
            }

            if (entry.Patient == 0)
            {
                unlinked++;
                continue;
            }

            stayIndex[key] = stays.Count;
            stays.Add(new CensusStay(entry.Patient, key, entry.Start, entry.End, entry.Timed, entry.Timed, EdArrival: null, HasEd: false, HasIcu: false));
        }

        List<(ulong Patient, double Days, bool FillsStay)> icuStays = [];
        List<CensusSegment> segments = [];
        foreach ((ulong key, Entry entry) in _encounters)
        {
            if (entry.Kind == ResourceKind.HospitalEncounter)
            {
                continue;
            }

            if (entry.Patient == 0 || !stayIndex.TryGetValue(entry.PartOf, out int index) || stays[index].Patient != entry.Patient)
            {
                unlinked++;
                continue;
            }

            CensusStay stay = stays[index];
            segments.Add(new CensusSegment(key, stay.Encounter, entry.Kind, entry.Patient, entry.Timed, entry.Start, entry.End));
            if (entry.Kind == ResourceKind.EdEncounter)
            {
                long? edArrival = entry.Timed ? Math.Min(stay.EdArrival ?? long.MaxValue, entry.Start) : stay.EdArrival;
                stays[index] = stay with { HasEd = true, EdArrival = edArrival, Timed = stay.Timed && entry.Timed };
            }
            else
            {
                stays[index] = stay with { HasIcu = true };
                if (entry.Timed)
                {
                    bool fillsStay = stay.HospitalTimed && entry.Start <= stay.Admit && entry.End >= stay.Discharge;
                    icuStays.Add((entry.Patient, (entry.End - entry.Start) / (double)CivilCalendar.SecondsPerDay, fillsStay));
                }
            }
        }

        CensusStay[] ordered = [.. stays.OrderBy(stay => stay.Patient)
            .ThenBy(stay => stay.Arrival)
            .ThenBy(stay => stay.Admit)
            .ThenBy(stay => stay.Discharge)
            .ThenBy(stay => stay.Encounter)];
        List<ReadOnlyMemory<CensusStay>> patients = [];
        for (int first = 0; first < ordered.Length;)
        {
            int end = first + 1;
            while (end < ordered.Length && ordered[end].Patient == ordered[first].Patient)
            {
                end++;
            }

            patients.Add(new ReadOnlyMemory<CensusStay>(ordered, first, end - first));
            first = end;
        }

        _assembled = new Assembled(
            patients,
            [.. icuStays.OrderBy(stay => stay.Patient).ThenBy(stay => stay.Days).ThenBy(stay => stay.FillsStay)],
            [.. segments.OrderBy(segment => segment.Encounter)],
            unlinked,
            ordered.LongCount(stay => !stay.Timed),
            ordered.Where(stay => stay.HospitalTimed).ToDictionary(stay => stay.Encounter, stay => stay.Discharge));

        // Everything later reads comes from the assembled stays; the per-encounter entries are no longer needed.
        _encounters.Clear();
        _encounters.TrimExcess();
        return _assembled;
    }

    // Start and End are epoch seconds when Timed, else 0; PartOf is the partOf encounter key, 0 for none.
    private readonly record struct Entry(ResourceKind Kind, ulong Patient, long Start, long End, bool Timed, ulong PartOf);

    private sealed record Assembled(
        IReadOnlyList<ReadOnlyMemory<CensusStay>> Patients,
        IReadOnlyList<(ulong Patient, double Days, bool FillsStay)> IcuStays,
        IReadOnlyList<CensusSegment> Segments,
        long Unlinked,
        long Untimed,
        IReadOnlyDictionary<ulong, long> Discharges);
}
