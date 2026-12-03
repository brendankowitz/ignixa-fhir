// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// The learner's duplicate index: for each duplicate group (a 64-bit identity of kind, patient, business identifier and
/// code) the 32-bit fingerprint of its first content, and for the groups with more than one record their size and a key
/// per further distinct content.
/// Each entry costs 12 bytes in an open-addressing table kept at most three quarters full, so about 16 to 24 bytes on
/// average. Not thread-safe.
/// </summary>
/// <remarks>
/// <see cref="Observe"/> depends only on which (identity, content) pairs came before, so over a corpus the number of each
/// outcome, and each group's final size, is the same in any record order: a group of n records with k distinct contents
/// gives one <see cref="Outcome.NewGroup"/>, k − 1 <see cref="Outcome.NewContent"/> and n − k
/// <see cref="Outcome.RepeatedContent"/>.
/// The index refuses to grow past <c>maxEntries</c> entries (<see cref="LearnOptions.MaxDuplicateIndexEntries"/>) and
/// past 2³⁰ slots per table, failing with a message instead of exhausting memory hours into a learn.
/// </remarks>
internal sealed class DuplicateIndex(long maxEntries)
{
    private const int InitialCapacity = 1 << 16;
    private const int MaxCapacity = 1 << 30;

    private readonly Table _groups = new();
    private readonly Table _contents = new();
    private readonly Table _sizes = new();

    /// <summary>How a record relates to the records of its group observed before it.</summary>
    public enum Outcome
    {
        /// <summary>The first record of its group.</summary>
        NewGroup,

        /// <summary>A record whose content an earlier record of its group already has: an exact copy.</summary>
        RepeatedContent,

        /// <summary>A record of a known group with a content none of the group's earlier records has.</summary>
        NewContent,
    }

    /// <summary>The entries held: groups, group sizes and further contents.</summary>
    public long Entries => _groups.Count + _contents.Count + _sizes.Count;

    /// <summary>
    /// Records a record of group <paramref name="identity"/> with content fingerprint <paramref name="content"/>, returning how
    /// it relates to the group's earlier records and the group's size with it.
    /// </summary>
    /// <exception cref="InvalidDataException">The index would exceed its ceiling.</exception>
    public (Outcome Outcome, uint GroupSize) Observe(ulong identity, uint content)
    {
        if (_groups.TryAdd(identity, content, out uint first, this))
        {
            return (Outcome.NewGroup, 1);
        }

        // A group's size is kept from its second record on, starting at 2.
        uint size = _sizes.TryAdd(identity, 2, out _, this) ? 2 : _sizes.Increment(identity);
        if (first == content)
        {
            return (Outcome.RepeatedContent, size);
        }

        return (_contents.TryAdd(StableHash.Mix(identity ^ StableHash.Mix(content)), 0, out _, this) ? Outcome.NewContent : Outcome.RepeatedContent, size);
    }

    private void EnsureRoom()
    {
        if (Entries >= maxEntries)
        {
            throw new InvalidDataException(string.Create(
                CultureInfo.InvariantCulture,
                $"The duplicate index reached its ceiling of {maxEntries} entries, about one per record with a business identifier (--max-duplicate-index, LearnOptions.MaxDuplicateIndexEntries). Raise it if memory allows (about 16 to 24 bytes an entry), or learn from a subset of the corpus's patients."));
        }
    }

    // Open addressing with linear probing over 64-bit keys (already uniform hashes) and 32-bit values; key 0 marks an
    // empty slot, so a key of 0 is stored as 1.
    private sealed class Table
    {
        private ulong[] _keys = new ulong[InitialCapacity];
        private uint[] _values = new uint[InitialCapacity];

        public long Count { get; private set; }

        // Adds key with value unless present; returns whether it was added, and the value held (the existing one if not).
        public bool TryAdd(ulong key, uint value, out uint held, DuplicateIndex owner)
        {
            key = key == 0 ? 1 : key;
            int mask = _keys.Length - 1;
            for (int slot = (int)(key & (ulong)mask); ; slot = (slot + 1) & mask)
            {
                if (_keys[slot] == key)
                {
                    held = _values[slot];
                    return false;
                }

                if (_keys[slot] == 0)
                {
                    owner.EnsureRoom();
                    if ((Count + 1) * 4 > _keys.Length * 3L)
                    {
                        Grow(owner);
                        return TryAdd(key, value, out held, owner);
                    }

                    _keys[slot] = key;
                    _values[slot] = value;
                    Count++;
                    held = value;
                    return true;
                }
            }
        }

        // Adds one to the value of a key known to be present and returns it, saturating at uint.MaxValue.
        public uint Increment(ulong key)
        {
            key = key == 0 ? 1 : key;
            int mask = _keys.Length - 1;
            int slot = (int)(key & (ulong)mask);
            while (_keys[slot] != key)
            {
                slot = (slot + 1) & mask;
            }

            if (_values[slot] < uint.MaxValue)
            {
                _values[slot]++;
            }

            return _values[slot];
        }

        private void Grow(DuplicateIndex owner)
        {
            if (_keys.Length >= MaxCapacity)
            {
                owner.EnsureRoom();
                throw new InvalidDataException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"The duplicate index cannot hold more than {MaxCapacity / 4 * 3} entries per table; learn from a subset of the corpus's patients."));
            }

            ulong[] keys = _keys;
            uint[] values = _values;
            _keys = new ulong[keys.Length * 2];
            _values = new uint[keys.Length * 2];
            int mask = _keys.Length - 1;
            for (int i = 0; i < keys.Length; i++)
            {
                if (keys[i] != 0)
                {
                    int slot = (int)(keys[i] & (ulong)mask);
                    while (_keys[slot] != 0)
                    {
                        slot = (slot + 1) & mask;
                    }

                    _keys[slot] = keys[i];
                    _values[slot] = values[i];
                }
            }
        }
    }
}
