// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// What generating a run's first patients produced (see <see cref="CalibrationRun.Measure"/>): the patients'
/// uncompressed NDJSON totals by resource kind, from which <see cref="PlanCalculator"/> takes per-patient averages; one
/// facility's reference totals, which a run repeats once per facility; how concentrated the patients' bytes were;
/// and how long generation took. Only <see cref="Elapsed"/> depends on the machine.
/// </summary>
public sealed class CalibrationResult
{
    /// <param name="patients">Patients generated; at least 1.</param>
    /// <param name="byKind">Totals over those patients by <see cref="ResourceKindInfo.Name"/>, bytes including each
    /// resource's newline; facility-scoped reference resources are not included.</param>
    /// <param name="topPercentByteShare">The share of the patients' bytes held by the largest 1% of patients (at least
    /// one patient); in <c>[0, 1]</c>.</param>
    /// <param name="elapsed">Time spent generating; not negative. Informational only: no estimate uses it.</param>
    /// <param name="facilityByKind">One facility's reference totals by kind name, bytes including each resource's
    /// newline; null or empty when the calibration has no reference resources.</param>
    /// <param name="patientsPerFacility">Consecutive patients per facility; at least 1. Irrelevant when
    /// <paramref name="facilityByKind"/> is empty.</param>
    /// <exception cref="ArgumentException">A value is outside the range documented above.</exception>
    public CalibrationResult(
        int patients,
        IReadOnlyDictionary<string, KindTotals> byKind,
        double topPercentByteShare,
        TimeSpan elapsed,
        IReadOnlyDictionary<string, KindTotals>? facilityByKind = null,
        int patientsPerFacility = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(patients, 1);
        ArgumentNullException.ThrowIfNull(byKind);
        if (!(topPercentByteShare is >= 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(topPercentByteShare), topPercentByteShare, "Must be in [0, 1].");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(patientsPerFacility, 1);

        Patients = patients;
        ByKind = Sorted(byKind);
        FacilityByKind = Sorted(facilityByKind ?? new Dictionary<string, KindTotals>());
        PatientsPerFacility = patientsPerFacility;
        TopPercentByteShare = topPercentByteShare;
        Elapsed = elapsed;
    }

    /// <summary>Patients generated.</summary>
    public int Patients { get; }

    /// <summary>The patients' totals by kind name, enumerated in ordinal key order.</summary>
    public IReadOnlyDictionary<string, KindTotals> ByKind { get; }

    /// <summary>One facility's reference totals by kind name, enumerated in ordinal key order.</summary>
    public IReadOnlyDictionary<string, KindTotals> FacilityByKind { get; }

    /// <summary>Consecutive patients per facility.</summary>
    public int PatientsPerFacility { get; }

    /// <summary>The share of the patients' bytes held by the largest 1% of patients.</summary>
    public double TopPercentByteShare { get; }

    /// <summary>Time spent generating, on this machine.</summary>
    public TimeSpan Elapsed { get; }

    /// <summary>
    /// Returns how many facilities a run of <paramref name="patients"/> emits: <c>ceil(patients / PatientsPerFacility)</c>,
    /// since a run emits each facility once, with its first patient.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="patients"/> is negative.</exception>
    public long FacilityCount(long patients)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(patients);
        return FacilityMath.Count(patients, PatientsPerFacility);
    }

    private static SortedDictionary<string, KindTotals> Sorted(IReadOnlyDictionary<string, KindTotals> totals) =>
        new(totals.ToDictionary(StringComparer.Ordinal), StringComparer.Ordinal);
}
