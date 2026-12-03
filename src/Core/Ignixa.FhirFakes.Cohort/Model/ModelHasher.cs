// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Hashes a model document by content, so key order, whitespace and number spelling never change the
/// hash. Manifests record the hash; any change to the canonical form invalidates every recorded hash.
/// </summary>
/// <remarks>
/// Canonical form: no whitespace; object keys sorted by ordinal UTF-16 order at every level; arrays in
/// order; strings escaped exactly as emitted resources escape them (<see cref="JsonStringEscaper"/>);
/// numbers that are integers of magnitude below 2^53 (or that fit a 64-bit integer as written) as plain
/// integers, every other number in shortest round-trip form (<c>"R"</c>, invariant culture).
/// </remarks>
internal static class ModelHasher
{
    private const double ExactIntegerLimit = 9007199254740992d; // 2^53

    /// <summary>
    /// Returns 32 lower-case hex digits of <see cref="StableHash.Hash128(ReadOnlySpan{byte}, ulong)"/>
    /// (seed 0) over the canonical UTF-8 form of <paramref name="document"/>.
    /// </summary>
    public static string Hash(JsonObject document)
    {
        byte[] canonical = Canonicalize(document);
        return StableHash.Hash128(canonical, seed: 0).ToString("x32", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Writes the canonical UTF-8 form of <paramref name="document"/>.
    /// </summary>
    public static byte[] Canonicalize(JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(document);
        using JsonDocument parsed = JsonSerializer.SerializeToDocument(document);
        var buffer = new ArrayBufferWriter<byte>();
        Write(parsed.RootElement, buffer);
        return buffer.WrittenSpan.ToArray();
    }

    private static void Write(JsonElement element, ArrayBufferWriter<byte> buffer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                WriteObject(element, buffer);
                break;
            case JsonValueKind.Array:
                buffer.Write("["u8);
                bool firstItem = true;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (!firstItem)
                    {
                        buffer.Write(","u8);
                    }

                    firstItem = false;
                    Write(item, buffer);
                }

                buffer.Write("]"u8);
                break;
            case JsonValueKind.String:
                WriteString(element.GetString()!, buffer);
                break;
            case JsonValueKind.Number:
                WriteAscii(FormatNumber(element), buffer);
                break;
            case JsonValueKind.True:
                buffer.Write("true"u8);
                break;
            case JsonValueKind.False:
                buffer.Write("false"u8);
                break;
            default:
                buffer.Write("null"u8);
                break;
        }
    }

    private static void WriteObject(JsonElement element, ArrayBufferWriter<byte> buffer)
    {
        buffer.Write("{"u8);
        bool first = true;
        foreach (JsonProperty property in element.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal))
        {
            if (!first)
            {
                buffer.Write(","u8);
            }

            first = false;
            WriteString(property.Name, buffer);
            buffer.Write(":"u8);
            Write(property.Value, buffer);
        }

        buffer.Write("}"u8);
    }

    private static string FormatNumber(JsonElement element)
    {
        if (element.TryGetInt64(out long integer))
        {
            return integer.ToString(CultureInfo.InvariantCulture);
        }

        if (!element.TryGetDouble(out double value))
        {
            // Out of double range; only reachable in free-form sections, and still deterministic.
            return element.GetRawText();
        }

        return value == Math.Floor(value) && Math.Abs(value) < ExactIntegerLimit
            ? ((long)value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("R", CultureInfo.InvariantCulture);
    }

    private static void WriteString(string value, ArrayBufferWriter<byte> buffer)
    {
        Span<byte> span = buffer.GetSpan(JsonStringEscaper.MaxLength(value) + 2);
        span[0] = (byte)'"';
        int written = JsonStringEscaper.Write(value, span[1..]);
        span[written + 1] = (byte)'"';
        buffer.Advance(written + 2);
    }

    private static void WriteAscii(string value, ArrayBufferWriter<byte> buffer)
    {
        Span<byte> span = buffer.GetSpan(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            span[i] = (byte)value[i];
        }

        buffer.Advance(value.Length);
    }
}
