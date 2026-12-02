// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// What <see cref="PlanCalculator.Estimate"/> sizes a run for: either a patient count or a target size, plus the
/// shard and part sizes and the compute assumptions. Byte sizes other than a <see cref="CompressedBasis"/> target
/// are uncompressed NDJSON bytes; a megabyte is 1,000,000 bytes.
/// </summary>
public sealed class PlanRequest
{
    /// <summary>The target size counts uncompressed NDJSON bytes (the default; "1 PB" means raw bytes).</summary>
    public const string RawBasis = "raw";

    /// <summary>The target size counts gzip-compressed bytes, converted to raw bytes with the compression ratio.</summary>
    public const string CompressedBasis = "compressed";

    /// <summary>The <c>run</c> command's default part size, 256 MB.</summary>
    public const long DefaultPartBytes = 256_000_000;

    /// <param name="patients">Patients in the run; exactly one of this and <paramref name="targetBytes"/> is set.</param>
    /// <param name="targetBytes">Run size to fill with whole patients, in <paramref name="sizeBasis"/> bytes.</param>
    /// <param name="sizeBasis"><see cref="RawBasis"/> or <see cref="CompressedBasis"/>.</param>
    /// <param name="compressionRatio">Raw bytes per compressed byte; finite and positive.</param>
    /// <param name="shardBytes">Raw bytes per shard to aim for; positive.</param>
    /// <param name="cores">Cores to estimate wall clock for; positive, and excludes <paramref name="deadline"/>.</param>
    /// <param name="deadline">Wall clock to estimate cores for; positive, and excludes <paramref name="cores"/>.</param>
    /// <param name="megabytesPerSecondPerCore">Assumed generation throughput per core; finite and positive.</param>
    /// <param name="partBytes">Raw bytes at which parts roll (<c>run --part-size</c>); positive.</param>
    /// <exception cref="ArgumentException">A value is outside the range documented above, or an exclusive pair is
    /// both set (or, for patients and target, both unset).</exception>
    public PlanRequest(
        long? patients,
        long? targetBytes,
        string sizeBasis,
        double compressionRatio,
        long shardBytes,
        int? cores,
        TimeSpan? deadline,
        double megabytesPerSecondPerCore,
        long partBytes = DefaultPartBytes)
    {
        ArgumentNullException.ThrowIfNull(sizeBasis);
        if (patients.HasValue == targetBytes.HasValue)
        {
            throw new ArgumentException("Set exactly one of the patient count and the target size.", nameof(patients));
        }

        if (cores.HasValue && deadline.HasValue)
        {
            throw new ArgumentException("Set at most one of cores and deadline.", nameof(cores));
        }

        if (sizeBasis is not (RawBasis or CompressedBasis))
        {
            throw new ArgumentException($"Size basis must be '{RawBasis}' or '{CompressedBasis}' (got '{sizeBasis}').", nameof(sizeBasis));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(patients ?? 0, nameof(patients));
        ArgumentOutOfRangeException.ThrowIfNegative(targetBytes ?? 0, nameof(targetBytes));
        RequirePositiveFinite(compressionRatio, nameof(compressionRatio));
        ArgumentOutOfRangeException.ThrowIfLessThan(shardBytes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(cores ?? 1, 1, nameof(cores));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(deadline ?? TimeSpan.MaxValue, TimeSpan.Zero, nameof(deadline));
        RequirePositiveFinite(megabytesPerSecondPerCore, nameof(megabytesPerSecondPerCore));
        ArgumentOutOfRangeException.ThrowIfLessThan(partBytes, 1);

        Patients = patients;
        TargetBytes = targetBytes;
        SizeBasis = sizeBasis;
        CompressionRatio = compressionRatio;
        ShardBytes = shardBytes;
        Cores = cores;
        Deadline = deadline;
        MegabytesPerSecondPerCore = megabytesPerSecondPerCore;
        PartBytes = partBytes;
    }

    /// <summary>Patients in the run, or null when sized by <see cref="TargetBytes"/>.</summary>
    public long? Patients { get; }

    /// <summary>Run size in <see cref="SizeBasis"/> bytes, or null when sized by <see cref="Patients"/>.</summary>
    public long? TargetBytes { get; }

    /// <summary><see cref="RawBasis"/> or <see cref="CompressedBasis"/>.</summary>
    public string SizeBasis { get; }

    /// <summary>Raw bytes per compressed byte.</summary>
    public double CompressionRatio { get; }

    /// <summary>Raw bytes per shard to aim for.</summary>
    public long ShardBytes { get; }

    /// <summary>Cores to estimate wall clock for, if any.</summary>
    public int? Cores { get; }

    /// <summary>Wall clock to estimate cores for, if any.</summary>
    public TimeSpan? Deadline { get; }

    /// <summary>Assumed generation throughput per core, in MB (10^6 bytes) per second.</summary>
    public double MegabytesPerSecondPerCore { get; }

    /// <summary>Raw bytes at which parts roll.</summary>
    public long PartBytes { get; }

    private static void RequirePositiveFinite(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            throw new ArgumentOutOfRangeException(name, value, "Must be finite and positive.");
        }
    }
}
