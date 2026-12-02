// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// Splits a run's patients into contiguous, balanced shard ranges.
/// </summary>
public static class ShardMath
{
    /// <summary>
    /// Returns shard <paramref name="index"/>'s patient range <c>[First, End)</c> when <paramref name="patients"/>
    /// patients are split into <paramref name="shards"/> shards: ranges are contiguous and in shard order, cover
    /// every patient exactly once, and the first <c>patients % shards</c> shards hold one extra patient.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="patients"/> is negative, <paramref name="shards"/>
    /// is less than 1, or <paramref name="index"/> is outside <c>[0, shards)</c>.</exception>
    public static (long First, long End) Range(long patients, int shards, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(patients);
        ArgumentOutOfRangeException.ThrowIfLessThan(shards, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, shards);

        // index * perShard <= patients, so neither term can overflow.
        long perShard = patients / shards;
        long extra = patients % shards;
        long first = (index * perShard) + Math.Min(index, extra);
        long end = first + perShard + (index < extra ? 1 : 0);
        return (first, end);
    }
}
