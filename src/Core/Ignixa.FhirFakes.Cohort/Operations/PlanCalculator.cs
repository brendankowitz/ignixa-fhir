// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// Sizes a run from a <see cref="CalibrationResult"/> by pure arithmetic: every figure is the calibration's
/// per-patient average scaled to the run, so equal inputs give equal estimates on every machine. Counts use decimal
/// arithmetic; only the compute figures (core-hours, wall clock, cores) are floating point.
/// </summary>
public static class PlanCalculator
{
    /// <summary>
    /// The share of calibration bytes held by the largest 1% of patients above which an estimate carries a heavy-tail
    /// warning: at 15%, those patients average fifteen times the mean patient, so the calibration's mean is visibly
    /// sensitive to which heavy patients it happened to include. A model whose per-patient size is only moderately skewed
    /// stays below it, so the warning flags unusually heavy tails and too-small calibrations rather than firing on every
    /// plan.
    /// </summary>
    public const double HeavyTailShareThreshold = 0.15;

    private const double BytesPerMegabyte = 1_000_000;
    private const double SecondsPerHour = 3_600;

    /// <summary>
    /// Estimates the run <paramref name="request"/> describes. A target size becomes the most whole patients whose
    /// average bytes fit it, each patient also carrying its share of a facility's reference bytes
    /// (<c>floor(target / (patientBytes / calibrationPatients + facilityBytes / patientsPerFacility))</c>, the target first
    /// multiplied by the compression ratio on the compressed basis). Per-kind totals are the patients' averages scaled
    /// to the patient count, rounded to the nearest unit, plus exactly one facility's reference totals per facility the
    /// run emits (<see cref="CalibrationResult.FacilityCount"/>). Shards are <c>ceil(bytes / shardBytes)</c>, at least 1
    /// and at most one per patient.
    /// </summary>
    /// <exception cref="InvalidOperationException">The request has a target size but the calibration produced no bytes.</exception>
    /// <exception cref="OverflowException">A count does not fit its type (for example, more than <see cref="long.MaxValue"/>
    /// patients or <see cref="int.MaxValue"/> shards).</exception>
    public static PlanEstimate Estimate(CalibrationResult calibration, PlanRequest request)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(request);

        long patients = request.Patients ?? PatientsForTarget(calibration, request);
        long facilities = calibration.FacilityCount(patients);
        var byKind = new SortedDictionary<string, KindTotals>(StringComparer.Ordinal);
        var holderLimits = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (string name in calibration.ByKind.Keys.Union(calibration.FacilityByKind.Keys, StringComparer.Ordinal))
        {
            KindTotals perPatients = calibration.ByKind.GetValueOrDefault(name, new KindTotals(0, 0));
            KindTotals perFacility = calibration.FacilityByKind.GetValueOrDefault(name, new KindTotals(0, 0));
            long patientResources = Scale(perPatients.Resources, patients, calibration.Patients);
            byKind.Add(name, new KindTotals(
                checked(patientResources + (facilities * perFacility.Resources)),
                checked(Scale(perPatients.Bytes, patients, calibration.Patients) + (facilities * perFacility.Bytes))));

            // A facility's reference resources all land in the one shard that owns it.
            holderLimits.Add(name, checked(patientResources + (perFacility.Resources > 0 ? facilities : 0)));
        }

        long resources = byKind.Values.Sum(totals => totals.Resources);
        long bytes = byKind.Values.Sum(totals => totals.Bytes);
        int shards = ShardCount(bytes, patients, request.ShardBytes);
        double coreHours = bytes / (request.MegabytesPerSecondPerCore * BytesPerMegabyte) / SecondsPerHour;
        return new PlanEstimate(
            patients,
            resources,
            bytes,
            byKind,
            shards,
            coreHours,
            WallClock: request.Cores is { } cores ? TimeSpan.FromHours(coreHours / cores) : null,
            CoresForDeadline: request.Deadline is { } deadline ? CoresFor(coreHours, deadline) : null,
            ObjectCount: ObjectCount(byKind, holderLimits, shards, request.PartBytes),
            HeavyTailWarning: calibration.TopPercentByteShare > HeavyTailShareThreshold);
    }

    private static long PatientsForTarget(CalibrationResult calibration, PlanRequest request)
    {
        decimal patientBytes = calibration.ByKind.Values.Sum(totals => totals.Bytes);
        decimal facilityBytes = calibration.FacilityByKind.Values.Sum(totals => totals.Bytes);
        if (patientBytes == 0 && facilityBytes == 0)
        {
            throw new InvalidOperationException("The calibration patients produced no bytes, so no patient count can be sized to a target.");
        }

        decimal target = request.TargetBytes!.Value;
        if (request.SizeBasis == PlanRequest.CompressedBasis)
        {
            target *= (decimal)request.CompressionRatio;
        }

        // target / (patientBytes / C + facilityBytes / ppf), over a common denominator and multiplied first so exact
        // quotients stay exact.
        decimal calibrationPatients = calibration.Patients;
        decimal patientsPerFacility = calibration.PatientsPerFacility;
        return (long)decimal.Floor(target * calibrationPatients * patientsPerFacility
            / ((patientBytes * patientsPerFacility) + (facilityBytes * calibrationPatients)));
    }

    private static long Scale(long calibrationTotal, long patients, int calibrationPatients) =>
        (long)Math.Round((decimal)calibrationTotal * patients / calibrationPatients, MidpointRounding.AwayFromZero);

    private static int ShardCount(long bytes, long patients, long shardBytes)
    {
        if (patients == 0)
        {
            return 1;
        }

        decimal bySize = Math.Max(1, Math.Ceiling((decimal)bytes / shardBytes));
        return (int)Math.Min(bySize, patients);
    }

    private static int CoresFor(double coreHours, TimeSpan deadline)
    {
        double cores = Math.Max(1, Math.Ceiling(coreHours / deadline.TotalHours));
        return cores <= int.MaxValue
            ? (int)cores
            : throw new OverflowException($"{cores} cores do not fit a 32-bit count.");
    }

    /// <summary>
    /// One manifest per shard, plus, for each kind, its parts in the shards that hold it: a kind appears in at most
    /// as many shards as it has holders (patient resources, plus the facilities for a reference kind, whose resources
    /// all go to the facility's owning shard), and each shard's share of the kind's bytes rolls into
    /// <c>ceil(share / partBytes)</c> parts.
    /// </summary>
    private static long ObjectCount(SortedDictionary<string, KindTotals> byKind, Dictionary<string, long> holderLimits, int shards, long partBytes)
    {
        long objects = shards;
        foreach ((string name, KindTotals totals) in byKind)
        {
            if (totals.Resources == 0)
            {
                continue;
            }

            long shardsWithKind = Math.Min(shards, holderLimits[name]);
            decimal partsPerShard = Math.Max(1, Math.Ceiling((decimal)totals.Bytes / shardsWithKind / partBytes));
            objects = checked(objects + (shardsWithKind * (long)partsPerShard));
        }

        return objects;
    }
}
