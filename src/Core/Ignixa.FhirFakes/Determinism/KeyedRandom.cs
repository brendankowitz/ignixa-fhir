// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Determinism;

/// <summary>
/// Counter-based random numbers: each value is a hash of its <see cref="DrawKey"/>, so draws need
/// no mutable generator state and are identical on any machine. Values are frozen.
/// </summary>
public static class KeyedRandom
{
    // Separates RNG draws from every other StableHash use of the same seed. The ASCII spelling is kept from the cohort
    // library; the value is frozen.
    private const ulong Domain = 0x636F686F72726E67UL;

    // SplitMix64's gamma. Slot is the field that varies fastest (long runs of consecutive draws in
    // one scope), and Mix over a low-Hamming-weight stride like c ^ 0, c ^ 1, ... is its weak case;
    // spreading the slot by the golden-ratio odd constant restores SplitMix64's own stream structure.
    private const ulong SlotGamma = 0x9E3779B97F4A7C15UL;

    private const double TwoToMinus53 = 1.0 / 9007199254740992.0;

    /// <summary>
    /// Returns the 64-bit value addressed by <paramref name="key"/>.
    /// </summary>
    public static ulong NextUInt64(in DrawKey key)
    {
        ulong h = StableHash.Mix(key.Seed ^ Domain);
        h = StableHash.Mix(h ^ (ulong)key.Entity);
        h = StableHash.Mix(h ^ (uint)key.Stream);
        h = StableHash.Mix(h ^ key.Scope);
        return StableHash.Mix(h ^ unchecked(key.Slot * SlotGamma));
    }

    /// <summary>
    /// Returns a uniform double in [0, 1) from the top 53 bits of <see cref="NextUInt64"/>. It can be exactly 0, which
    /// <see cref="DeterministicMath.NormalQuantile"/> rejects, so callers feeding it there clamp the draw first.
    /// </summary>
    public static double Uniform(in DrawKey key) => (NextUInt64(key) >> 11) * TwoToMinus53;
}
