// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Generation;

/// <summary>
/// Derives the id of a container resource (such as a Bundle) from the serialized JSON of its members, so the container
/// is exactly as reproducible as its contents: identical members give a stable id, and any difference in a member
/// (including its timestamps and values) gives a different one.
/// </summary>
/// <remarks>
/// The hashed key is frozen: the UTF-8 of <c>containerType</c>, then for each member a U+001F separator and the member's
/// <see cref="JsonNode.ToJsonString"/> (or <c>null</c>). It is written straight into one reused per-thread buffer, with
/// the writer options <see cref="JsonNode.ToJsonString"/> uses by default, instead of building each member's string and
/// joining them.
/// </remarks>
internal static class ContentIds
{
    private const ulong Domain = 0x62756E646C656964UL;

    // A buffer grown past this by one large container is dropped rather than kept by the thread.
    private const int RetainedCapacityLimit = 1024 * 1024;

    [ThreadStatic]
    private static ArrayBufferWriter<byte>? t_buffer;

    private static ReadOnlySpan<byte> Separator => "\u001F"u8;

    private static ReadOnlySpan<byte> Null => "null"u8;

    public static string Derive(string containerType, IEnumerable<JsonNode?> members)
    {
        ArgumentException.ThrowIfNullOrEmpty(containerType);
        ArgumentNullException.ThrowIfNull(members);

        // Taken, not shared, so a reentrant call on this thread gets a buffer of its own.
        ArrayBufferWriter<byte> buffer = t_buffer ?? new ArrayBufferWriter<byte>();
        t_buffer = null;
        try
        {
            WriteKey(buffer, containerType, members);
            return DeterministicIds.FormatUuidV8(StableHash.Hash128(buffer.WrittenSpan, Domain));
        }
        finally
        {
            buffer.ResetWrittenCount();
            if (buffer.Capacity <= RetainedCapacityLimit)
            {
                t_buffer = buffer;
            }
        }
    }

    private static void WriteKey(ArrayBufferWriter<byte> buffer, string containerType, IEnumerable<JsonNode?> members)
    {
        Span<byte> type = buffer.GetSpan(Encoding.UTF8.GetByteCount(containerType));
        buffer.Advance(Encoding.UTF8.GetBytes(containerType, type));

        // Default options, as JsonNode.ToJsonString() without options; the writer is reset after each member because it
        // writes only one top-level value.
        using var writer = new Utf8JsonWriter(buffer);
        foreach (JsonNode? member in members)
        {
            buffer.Write(Separator);
            if (member is null)
            {
                buffer.Write(Null);
                continue;
            }

            member.WriteTo(writer);
            writer.Flush();
            writer.Reset();
        }
    }
}