// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// A run's estimated size and cost (see <see cref="PlanCalculator.Estimate"/>). Bytes are uncompressed NDJSON bytes.
/// </summary>
/// <param name="Patients">Patients in the run.</param>
/// <param name="Resources">Resources across all kinds.</param>
/// <param name="Bytes">Bytes across all kinds.</param>
/// <param name="ByKind">Totals by <see cref="Engine.ResourceKindInfo.Name"/>, enumerated in ordinal key order.</param>
/// <param name="Shards">Shards to split the run into; at least 1 and, when there are patients, at most one per patient.</param>
/// <param name="CoreHours">Generation compute at the requested throughput per core.</param>
/// <param name="WallClock">Wall clock on the requested cores, when cores were given.</param>
/// <param name="CoresForDeadline">Cores needed to finish within the requested deadline, when one was given.</param>
/// <param name="ObjectCount">Files the run writes: estimated part files plus one manifest per shard.</param>
/// <param name="HeavyTailWarning">The calibration's largest 1% of patients held more than
/// <see cref="PlanCalculator.HeavyTailShareThreshold"/> of its bytes, so per-patient averages (and every figure
/// here) are less certain.</param>
public sealed record PlanEstimate(
    long Patients,
    long Resources,
    long Bytes,
    IReadOnlyDictionary<string, KindTotals> ByKind,
    int Shards,
    double CoreHours,
    TimeSpan? WallClock,
    int? CoresForDeadline,
    long ObjectCount,
    bool HeavyTailWarning);
