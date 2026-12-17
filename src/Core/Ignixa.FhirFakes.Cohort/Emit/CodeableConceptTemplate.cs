// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes the value of a CodeableConcept element in one of its <see cref="CodeForm"/>s:
/// <c>{"coding":[{"system":"…","code":"…","display":"…"}],"text":"…"}</c> in the standard or the local code system, or
/// <c>{"text":"…"}</c>. Whether a coding carries its display, and whether the concept carries the display again as its
/// <c>text</c>, is the element's shape, fixed at construction. A catalog entry's own system, when it names one, replaces
/// the standard system in the standard form; a concept without a code is written as text alone. The standard and local
/// systems are escaped once at construction. Stateless after construction, so thread-safe.
/// </summary>
internal sealed class CodeableConceptTemplate
{
    private readonly byte[] _standardOpen;
    private readonly byte[]? _localOpen;
    private readonly bool _display;
    private readonly bool _text;

    /// <param name="system">The standard code system, written for a code whose entry names none.</param>
    /// <param name="localSystem">The run's local code system, or null when the run has none.</param>
    /// <param name="display">Whether a coding carries the display.</param>
    /// <param name="text">Whether a coded concept also carries the display as its <c>text</c>.</param>
    /// <exception cref="ArgumentException">A system is empty.</exception>
    public CodeableConceptTemplate(string system, string? localSystem, bool display = true, bool text = false)
    {
        _standardOpen = BuildCodingOpen(system);
        _localOpen = localSystem is null ? null : BuildCodingOpen(localSystem);
        _display = display;
        _text = text;
    }

    private static ReadOnlySpan<byte> SystemOpen => "{\"coding\":[{\"system\":\""u8;

    private static ReadOnlySpan<byte> AfterSystem => "\",\"code\":\""u8;

    private static ReadOnlySpan<byte> AfterCode => "\",\"display\":\""u8;

    private static ReadOnlySpan<byte> CodingClose => "\"}]"u8;

    private static ReadOnlySpan<byte> CodedTextOpen => ",\"text\":\""u8;

    private static ReadOnlySpan<byte> TextOpen => "{\"text\":\""u8;

    private static ReadOnlySpan<byte> TextClose => "\"}"u8;

    private static ReadOnlySpan<byte> ObjectClose => "}"u8;

    /// <summary>
    /// The most bytes <see cref="Write"/> can write for <paramref name="code"/> (null for none), <paramref name="display"/>
    /// and the entry's <paramref name="system"/> (null for the standard one) in any form.
    /// </summary>
    /// <exception cref="ArgumentException">A value is empty.</exception>
    public int MaxLength(string? code, string display, string? system)
    {
        int displayLength = SlotLength(display);
        int textOnly = TextOpen.Length + displayLength + TextClose.Length;
        if (code is null)
        {
            return textOnly;
        }

        int open = Math.Max(system is null ? _standardOpen.Length : SystemOpen.Length + SlotLength(system) + AfterSystem.Length, _localOpen?.Length ?? 0);
        int coded = open + SlotLength(code) + (_display ? AfterCode.Length + displayLength : 0) + CodingClose.Length
            + (_text ? CodedTextOpen.Length + displayLength + TextClose.Length : ObjectClose.Length);
        return Math.Max(coded, textOnly);
    }

    /// <param name="code">The code, or null to write the display as text alone in any form.</param>
    /// <param name="system">The entry's code system, or null for the standard one; read only by <see cref="CodeForm.Standard"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="form"/> is <see cref="CodeForm.LocalSystem"/> but the template
    /// has no local system, or is undefined.</exception>
    public void Write(CodeForm form, string? code, string display, string? system, Span<byte> destination, ref int position)
    {
        if (form == CodeForm.TextOnly || code is null)
        {
            Append(TextOpen, destination, ref position);
            AppendString(display, destination, ref position);
            Append(TextClose, destination, ref position);
            return;
        }

        if (form == CodeForm.Standard && system is not null)
        {
            Append(SystemOpen, destination, ref position);
            AppendString(system, destination, ref position);
            Append(AfterSystem, destination, ref position);
        }
        else
        {
            Append(CodingOpen(form), destination, ref position);
        }

        AppendString(code, destination, ref position);
        if (_display)
        {
            Append(AfterCode, destination, ref position);
            AppendString(display, destination, ref position);
        }

        Append(CodingClose, destination, ref position);
        if (_text)
        {
            Append(CodedTextOpen, destination, ref position);
            AppendString(display, destination, ref position);
            Append(TextClose, destination, ref position);
        }
        else
        {
            Append(ObjectClose, destination, ref position);
        }
    }

    private static byte[] BuildCodingOpen(string system)
    {
        var segment = new ArrayBufferWriter<byte>();
        segment.Write(SystemOpen);
        AppendEscaped(segment, system);
        segment.Write(AfterSystem);
        return segment.WrittenSpan.ToArray();
    }

    private ReadOnlySpan<byte> CodingOpen(CodeForm form) => form switch
    {
        CodeForm.Standard => _standardOpen,
        CodeForm.LocalSystem => _localOpen ?? throw new ArgumentException("The run has no local code system to write a coding in.", nameof(form)),
        _ => throw new ArgumentException($"Undefined code form {form}.", nameof(form)),
    };
}
