// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Text;
using Ignixa.FhirFakes.Terminology;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes Medications as compact JSON objects (no trailing newline) by copying precompiled UTF-8 template segments
/// and filling typed slots between them, in FHIR R4 element order. A catalog entry is
/// <c>resourceType, id, meta{profile}, identifier[{system,value}], code{coding[{system RxNorm, code}]}, status "active"</c>,
/// its code in the entry's system instead of RxNorm when the entry names one; a compound is
/// <c>resourceType, id, meta{profile}, text{status "generated", div}, identifier[{system,value}], status "active",
/// ingredient[{itemReference{reference}}]</c>, one ingredient per catalog Medication in order, and a narrative of its text
/// in one XHTML paragraph. Both share the shape's medication identifier system. Stateless after construction, so one
/// instance is thread-safe.
/// </summary>
internal sealed class MedicationEmitter
{
    private readonly byte[] _catalogAfterId;
    private readonly byte[] _compoundAfterId;
    private readonly byte[] _compoundIdentifierOpen;
    private readonly int _catalogFixedLength;
    private readonly int _compoundFixedLength;

    public MedicationEmitter(ReferenceShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        _catalogAfterId = BuildIdentityPrefix(shape.MedicationProfile, shape.MedicationIdentifierSystem);
        _compoundAfterId = BuildMetaSegment(shape.CompoundMedicationProfile);
        var identifierOpen = new ArrayBufferWriter<byte>();
        identifierOpen.Write("\"},\"identifier\":[{\"system\":\""u8);
        AppendEscaped(identifierOpen, shape.MedicationIdentifierSystem, nameof(shape.MedicationIdentifierSystem));
        identifierOpen.Write("\",\"value\":\""u8);
        _compoundIdentifierOpen = identifierOpen.WrittenSpan.ToArray();
        _catalogFixedLength = Head.Length + _catalogAfterId.Length + IdentifierClose.Length + CodingClose.Length;
        _compoundFixedLength = Head.Length + _compoundAfterId.Length + NarrativeOpen.Length + _compoundIdentifierOpen.Length + IdentifierClose.Length
            + AfterIdentifier.Length + CompoundTail.Length;
    }

    private static ReadOnlySpan<byte> Head => "{\"resourceType\":\"Medication\",\"id\":\""u8;

    private static readonly byte[] CodingOpen = Encoding.UTF8.GetBytes(
        $",\"code\":{{\"coding\":[{{\"system\":\"{CodeSystems.RxNorm}\",\"code\":\"");

    private static ReadOnlySpan<byte> SystemCodingOpen => ",\"code\":{\"coding\":[{\"system\":\""u8;

    private static ReadOnlySpan<byte> AfterSystem => "\",\"code\":\""u8;

    private static ReadOnlySpan<byte> CodingClose => "\"}]},\"status\":\"active\"}"u8;

    private static ReadOnlySpan<byte> NarrativeOpen => ",\"text\":{\"status\":\"generated\",\"div\":\""u8;

    private static ReadOnlySpan<byte> AfterIdentifier => ",\"status\":\"active\",\"ingredient\":["u8;

    private static ReadOnlySpan<byte> IngredientOpen => "{\"itemReference\":{\"reference\":\"Medication/"u8;

    private static ReadOnlySpan<byte> IngredientClose => "\"}}"u8;

    private static ReadOnlySpan<byte> IngredientSeparator => ","u8;

    private static ReadOnlySpan<byte> CompoundTail => "]}"u8;

    /// <summary>The XHTML narrative of a compound: its text, XML-escaped, as one paragraph.</summary>
    public static string NarrativeDiv(string text)
    {
        var div = new StringBuilder("<div xmlns=\"http://www.w3.org/1999/xhtml\"><p>", text.Length + 54);
        foreach (char c in text)
        {
            switch (c)
            {
                case '&':
                    div.Append("&amp;");
                    break;
                case '<':
                    div.Append("&lt;");
                    break;
                case '>':
                    div.Append("&gt;");
                    break;
                default:
                    div.Append(c);
                    break;
            }
        }

        return div.Append("</p></div>").ToString();
    }

    /// <exception cref="ArgumentException">A string value is empty.</exception>
    public void WriteCatalogEntry(in MedicationValues values, IBufferWriter<byte> output)
    {
        int maxLength = _catalogFixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + (values.System is { } system ? SystemCodingOpen.Length + SlotLength(system, $"{nameof(values)}.{nameof(values.System)}") + AfterSystem.Length : CodingOpen.Length)
            + SlotLength(values.Code);
        Span<byte> span = output.GetSpan(maxLength);

        int position = 0;
        Append(Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_catalogAfterId, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        Append(IdentifierClose, span, ref position);
        if (values.System is { } codeSystem)
        {
            Append(SystemCodingOpen, span, ref position);
            AppendString(codeSystem, span, ref position);
            Append(AfterSystem, span, ref position);
        }
        else
        {
            Append(CodingOpen, span, ref position);
        }

        AppendString(values.Code, span, ref position);
        Append(CodingClose, span, ref position);

        output.Advance(position);
    }

    /// <exception cref="ArgumentException">There are no ingredients (FHIR forbids an empty array), or a string value
    /// is empty.</exception>
    public void WriteCompound(in CompoundMedicationValues values, IBufferWriter<byte> output)
    {
        IReadOnlyList<string> ingredients = values.IngredientIds;
        if (ingredients.Count == 0)
        {
            throw new ArgumentException("A compound needs at least one ingredient.", $"{nameof(values)}.{nameof(values.IngredientIds)}");
        }

        SlotLength(values.Text, $"{nameof(values)}.{nameof(values.Text)}");
        string div = NarrativeDiv(values.Text);
        int maxLength = _compoundFixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + SlotLength(div, $"{nameof(values)}.{nameof(values.Text)}")
            + ((ingredients.Count - 1) * IngredientSeparator.Length);
        foreach (string ingredient in ingredients)
        {
            maxLength += IngredientOpen.Length + SlotLength(ingredient, $"{nameof(values)}.{nameof(values.IngredientIds)}") + IngredientClose.Length;
        }

        Span<byte> span = output.GetSpan(maxLength);

        int position = 0;
        Append(Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_compoundAfterId, span, ref position);
        Append(NarrativeOpen, span, ref position);
        AppendString(div, span, ref position);
        Append(_compoundIdentifierOpen, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        Append(IdentifierClose, span, ref position);
        Append(AfterIdentifier, span, ref position);
        for (int i = 0; i < ingredients.Count; i++)
        {
            if (i > 0)
            {
                Append(IngredientSeparator, span, ref position);
            }

            Append(IngredientOpen, span, ref position);
            AppendString(ingredients[i], span, ref position);
            Append(IngredientClose, span, ref position);
        }

        Append(CompoundTail, span, ref position);

        output.Advance(position);
    }
}
