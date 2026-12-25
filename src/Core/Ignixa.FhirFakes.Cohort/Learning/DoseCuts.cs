// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Tells which medication orders the discharge cut short, for <see cref="ChainAnalyzer"/>: the engine plans an order's doses
/// from <c>chains.requestToAdministration.children</c> and gives those due before the discharge (<see cref="DoseSchedule"/>),
/// so an order given every dose that was due may have had more planned. Not thread-safe.
/// </summary>
/// <remarks>
/// <para>That needs the order's <c>authoredOn</c> instant, the timed hospital stay its <c>encounter</c> names and a whole number
/// of doses a day from its first <c>dosageInstruction.timing</c>: a <c>code</c> of <see cref="DosingFrequency"/>, or a
/// <c>repeat</c> with a <c>frequency</c> per <c>period</c> of hours or days. An order lacking any is one that cannot be told.</para>
/// <para>The engine cuts only the orders of drugs with <c>dosing</c>. A drug the learned formulary brings that the base model
/// has no dosing for is given every planned dose, so its orders were never cut.</para>
/// <para>Memory: per order, about 40 bytes; per Medication, two 64-bit hashes.</para>
/// </remarks>
internal sealed class DoseCuts(StayCensus census, ItemAnalyzer items, IReadOnlyDictionary<string, DrugSpec> baseDrugs)
{
    private const ulong DrugSeed = 0x6472_7567_636F_6465; // "drugcode"
    private const ulong MedicationSeed = 0x6D65_6469_6361_7421; // "medicat!"

    // Per order its authoring instant and doses a day (0 for either unknown), its encounter, and its drug's code or, when
    // IsReference, its Medication.
    private readonly Dictionary<ulong, (long AuthoredOn, int DosesPerDay, ulong Encounter, ulong Drug, bool IsReference)> _orders = [];
    private readonly Dictionary<ulong, ulong> _drugByMedication = [];
    private HashSet<ulong>? _neverCut;

    /// <summary>Observes a medication order, keyed <paramref name="order"/>.</summary>
    public void ObserveOrder(ulong order, JsonElement resource)
    {
        ulong encounter = FhirReference.IdOf(resource, "encounter", "Encounter") is { Length: > 0 } id ? StayCensus.EncounterKey(id) : 0;
        long authoredOn = FhirReference.StringProperty(resource, "authoredOn") is { } text && FhirDateTime.TryParse(text, out FhirDateTime value)
            ? value.EpochSeconds ?? 0
            : 0;
        (ulong drug, bool isReference) = FhirCoding.TryFirst(resource, "medicationCodeableConcept", out string code, out _)
            ? (StableHash.Hash64(code, DrugSeed), false)
            : FhirReference.IdOf(resource, "medicationReference", "Medication") is { Length: > 0 } medication
                ? (StableHash.Hash64(medication, MedicationSeed), true)
                : (0, false);
        (long, int, ulong, ulong, bool) entry = (authoredOn, DosesPerDay(resource), encounter, drug, isReference);

        // A repeated order merges order-independently.
        _orders[order] = _orders.TryGetValue(order, out (long, int, ulong, ulong, bool) existing) && existing.CompareTo(entry) < 0 ? existing : entry;
    }

    /// <summary>Observes a Medication an order may reference.</summary>
    public void ObserveMedication(JsonElement resource)
    {
        if (FhirReference.StringProperty(resource, "id") is { Length: > 0 } id && FhirCoding.TryFirst(resource, "code", out string code, out _))
        {
            _drugByMedication[StableHash.Hash64(id, MedicationSeed)] = StableHash.Hash64(code, DrugSeed);
        }
    }

    /// <summary>
    /// Whether <paramref name="order"/>, given <paramref name="doses"/> doses, may have been planned more, which the discharge
    /// then cut; null when that cannot be told.
    /// </summary>
    public bool? IsCut(ulong order, int doses)
    {
        (long authoredOn, int dosesPerDay, ulong encounter, ulong drug, bool isReference) = _orders[order];
        _neverCut ??= [.. (items.LearnedDrugCodes ?? new HashSet<string>()).Where(code => baseDrugs.GetValueOrDefault(code)?.Dosing is null).Select(code => StableHash.Hash64(code, DrugSeed))];
        if (_neverCut.Contains(isReference ? _drugByMedication.GetValueOrDefault(drug) : drug))
        {
            return false;
        }

        if (authoredOn == 0 || dosesPerDay == 0 || census.DischargeOf(encounter) is not { } discharge || discharge < authoredOn)
        {
            return null;
        }

        // An order given more doses than were due was not held to the schedule at all.
        return doses == new DoseSchedule(authoredOn, discharge, dosesPerDay).Count(int.MaxValue);
    }

    // The doses a day of the order's first dosage instruction, 0 when it gives no whole number of them.
    private static int DosesPerDay(JsonElement resource)
    {
        if (!resource.TryGetProperty("dosageInstruction", out JsonElement instructions) || instructions.ValueKind != JsonValueKind.Array
            || instructions.GetArrayLength() == 0 || instructions[0].ValueKind != JsonValueKind.Object
            || !instructions[0].TryGetProperty("timing", out JsonElement timing) || timing.ValueKind != JsonValueKind.Object)
        {
            return 0;
        }

        if (FhirCoding.TryFirst(timing, "code", out string code, out _) && DosingFrequency.DosesPerDay(code) is { } perDay)
        {
            return perDay;
        }

        if (!timing.TryGetProperty("repeat", out JsonElement repeat) || repeat.ValueKind != JsonValueKind.Object
            || !TryNumber(repeat, "frequency", out double frequency) || !TryNumber(repeat, "period", out double period))
        {
            return 0;
        }

        double days = FhirReference.StringProperty(repeat, "periodUnit") switch
        {
            "d" => period,
            "h" => period / 24,
            _ => 0,
        };
        double doses = days > 0 ? frequency / days : 0;
        double whole = Math.Round(doses);
        return whole is >= 1 and <= CivilCalendar.SecondsPerDay && Math.Abs(doses - whole) < 1e-9 ? (int)whole : 0;

        static bool TryNumber(JsonElement element, string property, out double number)
        {
            number = 0;
            return element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out number);
        }
    }
}
