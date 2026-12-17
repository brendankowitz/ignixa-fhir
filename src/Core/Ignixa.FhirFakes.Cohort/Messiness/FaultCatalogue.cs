// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Messiness;

/// <summary>
/// The closed fault catalogue: every <see cref="FaultKind"/> with the kinds it applies to and its evidence. A new fault
/// needs new evidence, a code change and an entry here; a model can only rate what this table lists.
/// </summary>
public static class FaultCatalogue
{
    // Kinds whose results carry a numeric value with a unit.
    private static readonly ResourceKind[] Measured =
    [
        ResourceKind.LabObservation,
        ResourceKind.EdObservation,
        ResourceKind.EdVitalSignsObservation,
        ResourceKind.IcuChartObservation,
        ResourceKind.IcuOutputObservation,
    ];

    // Kinds coded by a code and display from a clinical terminology.
    private static readonly ResourceKind[] Coded =
    [
        ResourceKind.HospitalCondition,
        ResourceKind.EdCondition,
        ResourceKind.HospitalProcedure,
        ResourceKind.EdProcedure,
        ResourceKind.IcuProcedure,
        ResourceKind.EdMedicationStatement,
    ];

    private static readonly ImmutableArray<FaultEntry> Entries =
    [
        Entry(FaultKind.UnitVariant, "Lab and chart results whose unit is written with a case or spelling variant of the usual unit.", Measured),
        Entry(FaultKind.MissingUnit, "Lab and chart results that carry a numeric value but no unit.", Measured),
        Entry(FaultKind.SentinelValue, "Lab and chart results recorded as a placeholder number such as 999999 instead of a measurement.", Measured),
        Entry(FaultKind.ImplausibleValue, "Lab and chart results with physiologically implausible readings.", Measured),
        Entry(FaultKind.FloatNoise, "Numeric results written with binary floating-point noise in their trailing digits.", Measured),
        Entry(
            FaultKind.ReducedDatePrecision,
            "Clinical event times recorded as a date only where the same field elsewhere holds a full dateTime.",
            [
                ResourceKind.LabSpecimen,
                ResourceKind.HospitalProcedure,
                ResourceKind.EdProcedure,
                ResourceKind.IcuProcedure,
                ResourceKind.MedicationRequest,
                ResourceKind.HospitalMedicationDispense,
                ResourceKind.EdMedicationDispense,
                ResourceKind.EdMedicationStatement,
                ResourceKind.HospitalMedicationAdministration,
                ResourceKind.IcuMedicationAdministration,
                ResourceKind.LabObservation,
            ]),
        Entry(FaultKind.TrailingWhitespace, "Displays and text values that end in whitespace.", [.. Coded, ResourceKind.LabObservation]),
        Entry(
            FaultKind.PlaceholderText,
            "Text values and comments replaced by a run of underscores, as left by redaction or an unfilled field.",
            [ResourceKind.EdMedicationStatement, ResourceKind.LabObservation]),
        Entry(FaultKind.FreeTextCode, "Coded elements that carry only free text, with no coding.", Coded),
        Entry(
            FaultKind.CodeSystemFallback,
            "Codes recorded in a local code system where the standard terminology is expected.",
            [.. Coded, ResourceKind.LabObservation]),
        Entry(
            FaultKind.DroppedOptionalLink,
            "Optional elements left out of otherwise complete records, such as a discharge disposition missing from a share of hospital encounters.",
            [ResourceKind.HospitalEncounter]),
        Entry(
            FaultKind.ExactDuplicate,
            "Records that appear twice with the same content and business identifier.",
            [
                ResourceKind.LabObservation,
                ResourceKind.EdVitalSignsObservation,
                ResourceKind.IcuChartObservation,
                ResourceKind.IcuOutputObservation,
            ]),
        Entry(
            FaultKind.DuplicateIdentifier,
            "Distinct results that share one business identifier, such as a repeated measurement filed under the first one's identifier.",
            [ResourceKind.LabObservation, ResourceKind.IcuChartObservation]),
        Entry(
            FaultKind.CorrectedStatus,
            "Results whose status is corrected rather than final.",
            [
                ResourceKind.LabObservation,
                ResourceKind.MicrobiologyTestObservation,
                ResourceKind.MicrobiologyOrganismObservation,
                ResourceKind.MicrobiologySusceptibilityObservation,
                ResourceKind.IcuChartObservation,
            ]),
        Entry(
            FaultKind.BoilerplateNarrative,
            "Results carrying a generic, repeated boilerplate narrative rather than text specific to the result.",
            [ResourceKind.LabObservation, ResourceKind.MicrobiologyTestObservation]),
    ];

    /// <summary>Gets every catalogued fault, in <see cref="FaultKind"/> order; <c>All[(int)kind].Kind == kind</c>.</summary>
    public static IReadOnlyList<FaultEntry> All { get; } = Entries;

    /// <summary>Gets the catalogue entry for <paramref name="kind"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not a defined value.</exception>
    public static FaultEntry Get(FaultKind kind)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)kind, (uint)Entries.Length, nameof(kind));
        return Entries[(int)kind];
    }

    /// <summary>Whether <paramref name="fault"/> may be injected into resources of <paramref name="kind"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fault"/> is not a defined value.</exception>
    internal static bool AppliesTo(FaultKind fault, ResourceKind kind) => Get(fault).AppliesTo.Contains(kind);

    /// <summary>
    /// Whether results of <paramref name="kind"/> are measurements: numeric values with a unit, which the value and unit
    /// faults apply to. Other kinds' quantities (a susceptibility's dilution-step MIC, say) are not measurements.
    /// </summary>
    internal static bool IsMeasured(ResourceKind kind) => Array.IndexOf(Measured, kind) >= 0;

    /// <summary>Finds a fault by its exact (case-sensitive) <see cref="FaultEntry.Name"/>.</summary>
    internal static bool TryGetByName(string name, [MaybeNullWhen(false)] out FaultEntry entry)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (FaultEntry candidate in Entries)
        {
            if (string.Equals(candidate.Name, name, StringComparison.Ordinal))
            {
                entry = candidate;
                return true;
            }
        }

        entry = null;
        return false;
    }

    private static FaultEntry Entry(FaultKind kind, string evidence, ResourceKind[] appliesTo)
    {
        ImmutableArray<ResourceKind> sorted = [.. appliesTo.Order()];
        return new(kind, sorted, evidence);
    }
}
