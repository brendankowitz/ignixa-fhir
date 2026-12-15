// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers.Binary;

namespace Ignixa.FhirFakes.Determinism;

/// <summary>
/// Derives resource ids as RFC 9562 UUID version 8 text (lowercase, hyphenated) from <see cref="StableHash"/>, so an id
/// is a pure function of its inputs and references can be computed without lookups. Values are frozen.
/// </summary>
public static class DeterministicIds
{
    /// <summary>
    /// Derives the id addressed by (<paramref name="seed"/>, <paramref name="domain"/>, <paramref name="discriminator"/>,
    /// <paramref name="scope"/>, <paramref name="localKey"/>).
    /// </summary>
    /// <param name="seed">The run seed.</param>
    /// <param name="domain">Separates id families; callers pick a distinct constant per family.</param>
    /// <param name="discriminator">Separates ids within a family, for example a resource kind.</param>
    /// <param name="scope">The owning entity, for example a patient or facility index.</param>
    /// <param name="localKey">Names the resource within its scope.</param>
    /// <exception cref="ArgumentNullException"><paramref name="localKey"/> is null.</exception>
    public static string Derive(ulong seed, ulong domain, uint discriminator, long scope, string localKey)
    {
        ArgumentNullException.ThrowIfNull(localKey);

        ulong keySeed = StableHash.Mix(seed ^ domain);
        keySeed = StableHash.Mix(keySeed ^ discriminator);
        keySeed = StableHash.Mix(keySeed ^ (ulong)scope);
        return FormatUuidV8(StableHash.Hash128(localKey, keySeed));
    }

    /// <summary>
    /// Formats 128 bits as a UUID version 8: the version in the high nibble of byte 6 and the RFC 9562 variant in the
    /// top bits of byte 8 replace 6 of the input bits.
    /// </summary>
    internal static string FormatUuidV8(UInt128 value)
    {
        ulong high = ((ulong)(value >> 64) & ~0xF000UL) | 0x8000UL;
        ulong low = ((ulong)value & 0x3FFFFFFFFFFFFFFFUL) | 0x8000000000000000UL;

        return string.Create(36, (high, low), static (chars, state) =>
        {
            Span<byte> bytes = stackalloc byte[16];
            BinaryPrimitives.WriteUInt64BigEndian(bytes, state.high);
            BinaryPrimitives.WriteUInt64BigEndian(bytes[8..], state.low);

            Span<char> hex = stackalloc char[32];
            Convert.TryToHexStringLower(bytes, hex, out _);

            hex[..8].CopyTo(chars);
            chars[8] = '-';
            hex[8..12].CopyTo(chars[9..]);
            chars[13] = '-';
            hex[12..16].CopyTo(chars[14..]);
            chars[18] = '-';
            hex[16..20].CopyTo(chars[19..]);
            chars[23] = '-';
            hex[20..].CopyTo(chars[24..]);
        });
    }
}
