// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Runtime.CompilerServices;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The shared pieces of the template emitters: building constant segments at construction and
/// filling slots into the one span each <c>Write</c> requests. Every string slot must be sized with
/// <see cref="SlotLength"/> before the span is requested, which is also where empty strings are
/// rejected: FHIR forbids <c>""</c>, so absence is modelled as <see langword="null"/> and an omitted key.
/// </summary>
internal static class TemplateWriter
{
    /// <summary>The segment that closes the identifier opened by <see cref="BuildIdentityPrefix"/> after its value slot.</summary>
    public static ReadOnlySpan<byte> IdentifierClose => "\"}]"u8;

    /// <summary>
    /// The most bytes <see cref="AppendString"/> can write for <paramref name="value"/>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty.</exception>
    public static int SlotLength(string value, [CallerArgumentExpression(nameof(value))] string? name = null)
    {
        if (value.Length == 0)
        {
            throw new ArgumentException($"{name} must not be empty; FHIR strings cannot be empty.", name);
        }

        return JsonStringEscaper.MaxLength(value);
    }

    public static void Append(ReadOnlySpan<byte> segment, Span<byte> destination, ref int position)
    {
        segment.CopyTo(destination[position..]);
        position += segment.Length;
    }

    public static void AppendString(string value, Span<byte> destination, ref int position) =>
        position += JsonStringEscaper.Write(value, destination[position..]);

    /// <summary>
    /// Appends a shape constant while building a segment at construction.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty.</exception>
    public static void AppendEscaped(ArrayBufferWriter<byte> output, string value, [CallerArgumentExpression(nameof(value))] string? name = null) =>
        output.Advance(JsonStringEscaper.Write(value, output.GetSpan(SlotLength(value, name))));

    /// <summary>
    /// The segment after the <c>id</c> slot of a resource without an identifier:
    /// <c>","meta":{"profile":["…"]}</c>.
    /// </summary>
    public static byte[] BuildMetaSegment(string profile)
    {
        var segment = new ArrayBufferWriter<byte>();
        WriteMeta(segment, profile);
        return segment.WrittenSpan.ToArray();
    }

    /// <summary>
    /// The segment between the <c>id</c> and <c>identifier.value</c> slots:
    /// <c>","meta":{"profile":["…"]},"identifier":[{"system":"…","value":"</c>, with a generated narrative
    /// <c>"text":{"status":"generated","div":"…"}</c> after <c>meta</c> when <paramref name="narrativeDiv"/> is set.
    /// </summary>
    /// <param name="narrativeDiv">The narrative's XHTML <c>div</c>, or null for none.</param>
    public static byte[] BuildIdentityPrefix(string profile, string identifierSystem, string? narrativeDiv = null)
    {
        var segment = new ArrayBufferWriter<byte>();
        WriteMeta(segment, profile);
        if (narrativeDiv is not null)
        {
            segment.Write(",\"text\":{\"status\":\"generated\",\"div\":\""u8);
            AppendEscaped(segment, narrativeDiv);
            segment.Write("\"}"u8);
        }

        segment.Write(",\"identifier\":[{\"system\":\""u8);
        AppendEscaped(segment, identifierSystem);
        segment.Write("\",\"value\":\""u8);
        return segment.WrittenSpan.ToArray();
    }

    private static void WriteMeta(ArrayBufferWriter<byte> segment, string profile)
    {
        segment.Write("\",\"meta\":{\"profile\":[\""u8);
        AppendEscaped(segment, profile, nameof(profile));
        segment.Write("\"]}"u8);
    }
}
