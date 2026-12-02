// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Generation;

/// <summary>
/// Derives the id of a container resource (such as a Bundle) from the references of its members, so the container
/// is exactly as reproducible as its contents: seeded members give a stable id, unseeded members a unique one.
/// </summary>
internal static class ContentIds
{
    private const ulong Domain = 0x62756E646C656964UL;
    private const char Separator = '\u001F';

    public static string Derive(string containerType, IEnumerable<string> memberReferences)
    {
        ArgumentException.ThrowIfNullOrEmpty(containerType);
        ArgumentNullException.ThrowIfNull(memberReferences);

        var key = string.Join(Separator, memberReferences.Prepend(containerType));
        return DeterministicIds.FormatUuidV8(StableHash.Hash128(key, Domain));
    }
}
