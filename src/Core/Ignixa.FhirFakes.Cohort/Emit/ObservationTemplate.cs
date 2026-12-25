// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The template segments every Observation emitter shares, from <c>resourceType</c> through
/// <c>subject.reference</c>: <c>{"resourceType":"Observation","id":"</c> [id] identity prefix
/// [identifier value] status/category/code prefix [code] <see cref="AfterCode"/> [display]
/// <see cref="AfterDisplay"/> [patient id]; and the <c>issued</c> and value elements several write.
/// </summary>
internal static class ObservationTemplate
{
    /// <summary>
    /// The XHTML of the boilerplate narrative a result carries under <c>BoilerplateNarrative</c>: authored generic text,
    /// the same on every result, as a release workflow stamps it.
    /// </summary>
    public const string BoilerplateNarrativeDiv =
        "<div xmlns=\"http://www.w3.org/1999/xhtml\"><p>This result has been reviewed and released by the laboratory. "
        + "Interpret it in the context of the clinical presentation.</p></div>";

    /// <summary>Every status, in index order, for emitters that prebuild a segment per status.</summary>
    public static readonly IReadOnlyList<ObservationStatus> Statuses = [ObservationStatus.Final, ObservationStatus.Corrected, ObservationStatus.Cancelled];

    public static ReadOnlySpan<byte> Head => "{\"resourceType\":\"Observation\",\"id\":\""u8;

    public static ReadOnlySpan<byte> AfterCode => "\",\"display\":\""u8;

    public static ReadOnlySpan<byte> AfterDisplay => "\"}]},\"subject\":{\"reference\":\"Patient/"u8;

    /// <summary>
    /// The segment between a whole code element (see <see cref="BuildBeforeCode"/>) and the <c>subject.reference</c> slot.
    /// </summary>
    public static ReadOnlySpan<byte> AfterCodeElement => ",\"subject\":{\"reference\":\"Patient/"u8;

    private static ReadOnlySpan<byte> CodingSystemOpen => "{\"coding\":[{\"system\":\""u8;

    private static ReadOnlySpan<byte> AfterCodingSystem => "\",\"code\":\""u8;

    private static ReadOnlySpan<byte> IssuedOpen => ",\"issued\":\""u8;

    private static ReadOnlySpan<byte> ValueQuantityKey => ",\"valueQuantity\":"u8;

    private static ReadOnlySpan<byte> ValueStringOpen => ",\"valueString\":\""u8;

    private static ReadOnlySpan<byte> DataAbsentReasonOpen =>
        ",\"dataAbsentReason\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/data-absent-reason\",\"code\":\""u8;

    private static ReadOnlySpan<byte> DataAbsentReasonClose => "\"}]}"u8;

    private static ReadOnlySpan<byte> Quote => "\""u8;

    /// <summary>The most bytes <see cref="AppendIssued"/> writes: <c>,"issued":"…"</c> with an instant to the second.</summary>
    public static int IssuedLength => IssuedOpen.Length + IsoInstantWriter.SecondLength + Quote.Length;

    /// <summary>
    /// Appends <c>,"issued":"…"</c> for <paramref name="issuedEpoch"/> (Unix seconds) as a FHIR <c>instant</c>, a US-Eastern
    /// local time to the second with its offset; nothing when null.
    /// </summary>
    public static void AppendIssued(long? issuedEpoch, Span<byte> destination, ref int position)
    {
        if (issuedEpoch is { } issued)
        {
            TemplateWriter.Append(IssuedOpen, destination, ref position);
            position += IsoInstantWriter.Write(issued, TimePrecision.Second, destination[position..]);
            TemplateWriter.Append(Quote, destination, ref position);
        }
    }

    /// <summary>
    /// The most bytes <see cref="AppendValue"/> writes for observation <paramref name="id"/>'s one value form;
    /// <paramref name="quantityLength"/> is the most a quantity in its unit takes.
    /// </summary>
    /// <exception cref="ArgumentException">Not exactly one form is set, or its text, code or display is empty; reported under
    /// the values' property names.</exception>
    public static int ValueMaxLength(string id, bool hasValue, string? text, CodedValue? absentReason, int quantityLength)
    {
        if ((hasValue ? 1 : 0) + (text is null ? 0 : 1) + (absentReason.HasValue ? 1 : 0) != 1)
        {
            throw new ArgumentException($"Observation '{id}' must have exactly one of Value, ValueString and DataAbsentReason.", nameof(id));
        }

        if (hasValue)
        {
            return ValueQuantityKey.Length + quantityLength;
        }

        return text is not null
            ? ValueStringOpen.Length + TemplateWriter.SlotLength(text, "values.ValueString") + Quote.Length
            : DataAbsentReasonOpen.Length + TemplateWriter.SlotLength(absentReason!.Value.Code, "values.DataAbsentReason.Code") + AfterCode.Length
                + TemplateWriter.SlotLength(absentReason.Value.Display, "values.DataAbsentReason.Display") + DataAbsentReasonClose.Length;
    }

    /// <summary>
    /// Appends an observation's one value form: <c>valueQuantity</c> in <paramref name="unit"/>, <c>valueString</c>, or, for a
    /// result without a value, <c>dataAbsentReason</c> as one coding of the HL7 <c>data-absent-reason</c> code system.
    /// </summary>
    public static void AppendValue(
        in DecimalLiteral? value, string? text, in CodedValue? absentReason, string? unit, string? unitCode, Span<byte> destination, ref int position)
    {
        if (value is { } quantity)
        {
            TemplateWriter.Append(ValueQuantityKey, destination, ref position);
            QuantityTemplate.AppendQuantity(quantity, unit, unitCode, destination, ref position);
        }
        else if (text is not null)
        {
            TemplateWriter.Append(ValueStringOpen, destination, ref position);
            TemplateWriter.AppendString(text, destination, ref position);
            TemplateWriter.Append(Quote, destination, ref position);
        }
        else
        {
            CodedValue reason = absentReason!.Value;
            TemplateWriter.Append(DataAbsentReasonOpen, destination, ref position);
            TemplateWriter.AppendString(reason.Code, destination, ref position);
            TemplateWriter.Append(AfterCode, destination, ref position);
            TemplateWriter.AppendString(reason.Display, destination, ref position);
            TemplateWriter.Append(DataAbsentReasonClose, destination, ref position);
        }
    }

    /// <summary>
    /// The segment between the <c>identifier.value</c> and <c>code.coding[0].code</c> slots: the
    /// <paramref name="status"/>, one observation-category coding with <paramref name="categoryCode"/> and its display, and the
    /// start of the code coding in <paramref name="codeSystem"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The category is not an observation-category code, or the system is empty.</exception>
    public static byte[] BuildAfterIdentifierValue(string categoryCode, string codeSystem, ObservationStatus status = ObservationStatus.Final)
    {
        var segment = new ArrayBufferWriter<byte>();
        segment.Write(BuildBeforeCode(categoryCode, status));
        segment.Write(CodingSystemOpen);
        TemplateWriter.AppendEscaped(segment, codeSystem);
        segment.Write(AfterCodingSystem);
        return segment.WrittenSpan.ToArray();
    }

    /// <summary>
    /// The most bytes <see cref="AppendBeforeCodeSlot"/> writes beyond its prebuilt segment for an entry's
    /// <paramref name="system"/>: 0 for none.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="system"/> is empty.</exception>
    public static int SystemSlotLength(string? system) =>
        system is null ? 0 : CodingSystemOpen.Length + TemplateWriter.SlotLength(system) + AfterCodingSystem.Length;

    /// <summary>
    /// Appends the segment between the <c>identifier.value</c> and <c>code.coding[0].code</c> slots: the shape's prebuilt
    /// <paramref name="afterIdentifierValue"/> (<see cref="BuildAfterIdentifierValue"/>) or, for a catalog entry naming its
    /// own <paramref name="system"/>, <paramref name="beforeCode"/> (<see cref="BuildBeforeCode"/>, of the same status and
    /// category) and a coding opened in that system.
    /// </summary>
    public static void AppendBeforeCodeSlot(
        ReadOnlySpan<byte> afterIdentifierValue, ReadOnlySpan<byte> beforeCode, string? system, Span<byte> destination, ref int position)
    {
        if (system is null)
        {
            TemplateWriter.Append(afterIdentifierValue, destination, ref position);
            return;
        }

        TemplateWriter.Append(beforeCode, destination, ref position);
        TemplateWriter.Append(CodingSystemOpen, destination, ref position);
        TemplateWriter.AppendString(system, destination, ref position);
        TemplateWriter.Append(AfterCodingSystem, destination, ref position);
    }

    /// <summary>
    /// The segment between the <c>identifier.value</c> slot and the value of the <c>code</c> element: the
    /// <paramref name="status"/>, one observation-category coding with <paramref name="categoryCode"/> and its display, and the
    /// <c>code</c> key, for emitters that write the whole code element
    /// (<see cref="CodeableConceptTemplate"/>) followed by <see cref="AfterCodeElement"/>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="categoryCode"/> is not a code of the observation-category code system.</exception>
    public static byte[] BuildBeforeCode(string categoryCode, ObservationStatus status = ObservationStatus.Final)
    {
        var segment = new ArrayBufferWriter<byte>();
        segment.Write("\"}],\"status\":\""u8);
        TemplateWriter.AppendEscaped(segment, StatusCode(status));
        segment.Write("\",\"category\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/observation-category\",\"code\":\""u8);
        TemplateWriter.AppendEscaped(segment, categoryCode);
        segment.Write("\",\"display\":\""u8);
        TemplateWriter.AppendEscaped(segment, CategoryDisplay(categoryCode));
        segment.Write("\"}]}],\"code\":"u8);
        return segment.WrittenSpan.ToArray();
    }

    private static string StatusCode(ObservationStatus status) => status switch
    {
        ObservationStatus.Final => "final",
        ObservationStatus.Corrected => FaultValues.CorrectedStatus,
        ObservationStatus.Cancelled => "cancelled",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unmapped observation status."),
    };

    // The displays of the R4 observation-category code system (http://terminology.hl7.org/CodeSystem/observation-category).
    private static string CategoryDisplay(string code) => code switch
    {
        "social-history" => "Social History",
        "vital-signs" => "Vital Signs",
        "imaging" => "Imaging",
        "laboratory" => "Laboratory",
        "procedure" => "Procedure",
        "survey" => "Survey",
        "exam" => "Exam",
        "therapy" => "Therapy",
        "activity" => "Activity",
        _ => throw new ArgumentException($"'{code}' is not a code of the observation-category code system.", nameof(code)),
    };
}
