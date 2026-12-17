// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Counts distinct patient keys up to a cap: <see cref="Count"/> is exactly <c>min(Cap, distinct patients added)</c>,
/// whatever the order they were added in, with memory bounded by the cap. Enough for suppression, which only asks whether
/// a cell rests on at least a threshold of patients, and for knot counts, which saturate.
/// </summary>
/// <remarks>
/// Which keys are kept once the cap is reached depends on the order of additions, so only <see cref="Count"/> is
/// observable: the union of capped counters capped again (<see cref="UnionWith"/>) also counts
/// <c>min(Cap, distinct patients of all of them)</c> exactly, since a full counter alone already reaches the cap. Not
/// thread-safe.
/// </remarks>
internal sealed class PatientCounter
{
    // Up to this cap the keys sit in an array searched linearly (cheaper than a hash set for the per-bucket counters of
    // a sketch, of which there are thousands); above it in a hash set.
    private const int ArrayCap = 32;

    private readonly ulong[]? _array;
    private readonly HashSet<ulong>? _set;
    private int _count;

    /// <summary>Creates a counter that saturates at <paramref name="cap"/> patients; at least 1.</summary>
    public PatientCounter(int cap)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cap, 1);
        Cap = cap;
        if (cap <= ArrayCap)
        {
            _array = new ulong[cap];
        }
        else
        {
            _set = [];
        }
    }

    /// <summary>The most patients counted.</summary>
    public int Cap { get; }

    /// <summary>The distinct patients added, at most <see cref="Cap"/>.</summary>
    public int Count => _count;

    /// <summary>Counts <paramref name="patient"/> unless it was counted before or the cap is reached.</summary>
    public void Add(ulong patient)
    {
        if (_count == Cap)
        {
            return;
        }

        if (_array is not null)
        {
            if (Array.IndexOf(_array, patient, 0, _count) < 0)
            {
                _array[_count++] = patient;
            }
        }
        else if (_set!.Add(patient))
        {
            _count++;
        }
    }

    /// <summary>Counts every patient <paramref name="other"/> kept, up to this counter's cap.</summary>
    public void UnionWith(PatientCounter other)
    {
        ArgumentNullException.ThrowIfNull(other);
        foreach (ulong patient in other.Keys())
        {
            if (_count == Cap)
            {
                return;
            }

            Add(patient);
        }
    }

    /// <summary>A counter with the same cap and keys.</summary>
    public PatientCounter Copy()
    {
        var copy = new PatientCounter(Cap);
        copy.UnionWith(this);
        return copy;
    }

    /// <summary>The keys kept (all of them below the cap); their order and, at the cap, their choice are unspecified.</summary>
    public IEnumerable<ulong> Keys() => _array is not null ? _array.Take(_count) : _set!;
}
