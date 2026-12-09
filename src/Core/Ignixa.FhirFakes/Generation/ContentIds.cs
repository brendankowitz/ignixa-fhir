// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Generation;

/// <summary>
/// Derives the id of a container resource (such as a Bundle) from the serialized JSON of its members, so the container
/// is exactly as reproducible as its contents: identical members give a stable id, and any difference in a member
/// (including its timestamps and values) gives a different one.
/// </summary>
internal static class ContentIds
{
    private const ulong Domain = 0x62756E646C656964UL;
    private const char Separator = '\u001F';

    public static string Derive(string containerType, IEnumerable<JsonNode?> members)
    {
        ArgumentException.ThrowIfNullOrEmpty(containerType);
        ArgumentNullException.ThrowIfNull(members);

        var key = string.Join(Separator, members.Select(member => member?.ToJsonString() ?? "null").Prepend(containerType));
        return DeterministicIds.FormatUuidV8(StableHash.Hash128(key, Domain));
    }
}
