// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Collections.Immutable;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Messiness;

/// <summary>
/// A ledger that only counts injected faults by fault. Not thread-safe: use one per generating thread (one per shard).
/// </summary>
public sealed class FaultCounter : IFaultLedger
{
    private readonly long[] _counts = new long[FaultCatalogue.All.Count];

    /// <summary>
    /// Gets a snapshot of the counts so far, keyed by <see cref="FaultEntry.Name"/> in ordinal order; faults never
    /// recorded are absent. Later records do not change a snapshot already taken.
    /// </summary>
    public IReadOnlyDictionary<string, long> Counts
    {
        get
        {
            ImmutableSortedDictionary<string, long>.Builder counts = ImmutableSortedDictionary.CreateBuilder<string, long>(StringComparer.Ordinal);
            for (int fault = 0; fault < _counts.Length; fault++)
            {
                if (_counts[fault] > 0)
                {
                    counts.Add(FaultCatalogue.All[fault].Name, _counts[fault]);
                }
            }

            return counts.ToImmutable();
        }
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="resourceId"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fault"/> is not a defined value.</exception>
    public void Record(ResourceKind kind, string resourceId, FaultKind fault)
    {
        ArgumentNullException.ThrowIfNull(resourceId);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)fault, (uint)_counts.Length, nameof(fault));
        _counts[(int)fault]++;
    }
}
