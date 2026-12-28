// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Cli.Running;

/// <summary>
/// What one <see cref="ShardRunner"/> invocation generates and the limits it runs under. Byte quantities are
/// uncompressed NDJSON bytes, even when parts are stored compressed.
/// </summary>
internal sealed class RunOptions
{
    /// <exception cref="ArgumentOutOfRangeException">A value is outside the range documented on its property.</exception>
    public RunOptions(
        int shardIndex,
        long firstPatient,
        long endPatient,
        int parallelism,
        long partSize,
        long maxPatients,
        long maxBytes,
        bool compress,
        bool force,
        long? ledgerCap = null,
        bool selfContained = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(shardIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(firstPatient);
        ArgumentOutOfRangeException.ThrowIfLessThan(endPatient, firstPatient);
        ArgumentOutOfRangeException.ThrowIfLessThan(parallelism, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(partSize, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(maxPatients);
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        if (ledgerCap is { } cap)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(cap, nameof(ledgerCap));
        }

        ShardIndex = shardIndex;
        FirstPatient = firstPatient;
        EndPatient = endPatient;
        Parallelism = parallelism;
        PartSize = partSize;
        MaxPatients = maxPatients;
        MaxBytes = maxBytes;
        Compress = compress;
        Force = force;
        LedgerCap = ledgerCap;
        SelfContained = selfContained;
    }

    /// <summary>The shard written (names its parts and manifest); non-negative.</summary>
    public int ShardIndex { get; }

    /// <summary>First patient index, inclusive; non-negative.</summary>
    public long FirstPatient { get; }

    /// <summary>Last patient index, exclusive; at least <see cref="FirstPatient"/>.</summary>
    public long EndPatient { get; }

    /// <summary>Patients in the shard.</summary>
    public long Patients => EndPatient - FirstPatient;

    /// <summary>Worker threads generating patients; at least 1. Never affects the bytes written.</summary>
    public int Parallelism { get; }

    /// <summary>A part rolls at the first patient boundary at or past this many bytes; at least 1.</summary>
    public long PartSize { get; }

    /// <summary>A shard with more patients is refused before anything is written; non-negative.</summary>
    public long MaxPatients { get; }

    /// <summary>The shard stops, incomplete, before writing a patient that would take it past this many bytes; non-negative.</summary>
    public long MaxBytes { get; }

    /// <summary>Store parts gzip-compressed (<c>.ndjson.gz</c>).</summary>
    public bool Compress { get; }

    /// <summary>Regenerate the shard even when it is already complete.</summary>
    public bool Force { get; }

    /// <summary>
    /// Write the shard's fault ledger (<see cref="Operations.RunLayout.LedgerPath"/>) holding at most this many lines;
    /// null writes none. Non-negative. Never affects the parts or the manifest.
    /// </summary>
    public long? LedgerCap { get; }

    /// <summary>
    /// Also write the reference resources of the first patient's facility when an earlier patient, outside this shard, owns
    /// them, so every reference in the shard resolves within it. For a patient range that is a run of its own; shards of one
    /// run leave it off, or two of them would write the same facility.
    /// </summary>
    public bool SelfContained { get; }
}
