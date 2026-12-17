// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers.Binary;
using Ignixa.FhirFakes.Cohort.Engine;

namespace Ignixa.FhirFakes.Cohort.Primitives;

/// <summary>
/// Derives resource ids as RFC 9562 UUID version 8 text (lowercase, hyphenated) from stable hashes,
/// so an id is a pure function of its inputs and references can be computed without lookups.
/// Values are frozen.
/// </summary>
internal static class DeterministicIds
{
    // Distinct tags keep patient-scoped and facility-scoped ids in disjoint hash domains.
    private const ulong PatientDomain = 0x636F686F72746964UL;
    private const ulong ReferenceDomain = 0x636F686F72747266UL;

    /// <summary>
    /// Derives the id of a patient-scoped resource.
    /// </summary>
    public static string Derive(ulong seed, ResourceKind kind, long patient, string localKey) =>
        Format(Hash(PatientDomain, seed, kind, patient, localKey));

    /// <summary>
    /// Derives the id of a facility-scoped reference resource (organization, locations, medications).
    /// </summary>
    public static string DeriveReference(ulong seed, ResourceKind kind, long facility, string localKey) =>
        Format(Hash(ReferenceDomain, seed, kind, facility, localKey));

    private static UInt128 Hash(ulong domain, ulong seed, ResourceKind kind, long scope, string localKey)
    {
        ulong keySeed = StableHash.Mix(seed ^ domain);
        keySeed = StableHash.Mix(keySeed ^ (uint)kind);
        keySeed = StableHash.Mix(keySeed ^ (ulong)scope);
        return StableHash.Hash128(localKey, keySeed);
    }

    private static string Format(UInt128 hash)
    {
        // Version 8 in the high nibble of byte 6; RFC 9562 variant (binary 10) in the top bits of byte 8.
        ulong high = ((ulong)(hash >> 64) & ~0xF000UL) | 0x8000UL;
        ulong low = ((ulong)hash & 0x3FFFFFFFFFFFFFFFUL) | 0x8000000000000000UL;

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
