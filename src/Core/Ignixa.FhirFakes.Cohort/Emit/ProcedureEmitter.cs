// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Text;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Terminology;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes a completed procedure as one compact JSON object (no trailing newline) by copying precompiled UTF-8
/// template segments and filling typed slots between them, in FHIR R4 element order:
/// <c>resourceType, id, meta{profile}, identifier[{system,value}], status "completed", category?{coding[{system SNOMED CT,
/// code, display}]}, code{coding[{system,code,display}]} (or code{text}, see <see cref="CodeForm"/>), subject{reference},
/// encounter{reference}, performedDateTime | performedPeriod{start,end}, bodySite?[{coding[{system SNOMED CT, code,
/// display}]}]</c>, the times at <see cref="ProcedureValues.PerformedPrecision"/>. Stateless after construction, so one
/// instance is thread-safe.
/// </summary>
internal sealed class ProcedureEmitter
{
    private readonly byte[] _afterId;
    private readonly CodeableConceptTemplate _code;
    private readonly int _fixedLength;

    /// <param name="shape">The kind's canonicals and code system.</param>
    /// <param name="localCodeSystem">The run's local code system, needed only to write <see cref="CodeForm.LocalSystem"/>.</param>
    public ProcedureEmitter(ProcedureShape shape, string? localCodeSystem = null)
    {
        ArgumentNullException.ThrowIfNull(shape);

        _afterId = BuildIdentityPrefix(shape.Profile, shape.IdentifierSystem);
        _code = new CodeableConceptTemplate(shape.CodeSystem, localCodeSystem);
        _fixedLength = Head.Length + _afterId.Length + AfterIdentifierValue.Length + CodeKey.Length + AfterCode.Length + AfterPatient.Length
            + IsoInstantWriter.SecondLength + Tail.Length;
    }

    private static ReadOnlySpan<byte> Head => "{\"resourceType\":\"Procedure\",\"id\":\""u8;

    private static ReadOnlySpan<byte> AfterIdentifierValue => "\"}],\"status\":\"completed\""u8;

    private static ReadOnlySpan<byte> CategoryKey => ",\"category\":"u8;

    private static ReadOnlySpan<byte> CodeKey => ",\"code\":"u8;

    private static readonly byte[] SnomedConceptOpen = Encoding.UTF8.GetBytes($"{{\"coding\":[{{\"system\":\"{CodeSystems.SnomedCt}\",\"code\":\"");

    private static ReadOnlySpan<byte> ConceptAfterCode => "\",\"display\":\""u8;

    private static ReadOnlySpan<byte> ConceptClose => "\"}]}"u8;

    private static ReadOnlySpan<byte> BodySiteOpen => ",\"bodySite\":["u8;

    private static ReadOnlySpan<byte> BodySiteClose => "]"u8;

    private static ReadOnlySpan<byte> AfterCode => ",\"subject\":{\"reference\":\"Patient/"u8;

    private static ReadOnlySpan<byte> AfterPatient => "\"},\"encounter\":{\"reference\":\"Encounter/"u8;

    private static ReadOnlySpan<byte> PerformedDateTimeOpen => "\"},\"performedDateTime\":\""u8;

    private static ReadOnlySpan<byte> PerformedDateTimeTail => "\""u8;

    private static ReadOnlySpan<byte> PerformedPeriodOpen => "\"},\"performedPeriod\":{\"start\":\""u8;

    private static ReadOnlySpan<byte> PeriodEndOpen => "\",\"end\":\""u8;

    private static ReadOnlySpan<byte> PerformedPeriodTail => "\"}"u8;

    private static ReadOnlySpan<byte> Tail => "}"u8;

    /// <exception cref="ArgumentException">The performed period ends before it starts, a string value is empty, or the code
    /// form needs a local system the emitter lacks.</exception>
    public void Write(in ProcedureValues values, IBufferWriter<byte> output)
    {
        if (values.PerformedEnd < values.PerformedStart)
        {
            throw new ArgumentException(
                $"Procedure '{values.Id}' ends ({values.PerformedEnd}) before it starts ({values.PerformedStart}).",
                $"{nameof(values)}.{nameof(values.PerformedEnd)}");
        }

        Span<byte> span = output.GetSpan(MaxLength(in values));

        int position = 0;
        Append(Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_afterId, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        Append(AfterIdentifierValue, span, ref position);
        if (values.Category is { } category)
        {
            Append(CategoryKey, span, ref position);
            AppendSnomedConcept(category, span, ref position);
        }

        Append(CodeKey, span, ref position);
        _code.Write(values.CodeForm, values.Code, values.Display, values.System, span, ref position);
        Append(AfterCode, span, ref position);
        AppendString(values.PatientId, span, ref position);
        Append(AfterPatient, span, ref position);
        AppendString(values.EncounterId, span, ref position);

        if (values.PerformedEnd is { } end)
        {
            Append(PerformedPeriodOpen, span, ref position);
            position += IsoInstantWriter.Write(values.PerformedStart, values.PerformedPrecision, span[position..]);
            Append(PeriodEndOpen, span, ref position);
            position += IsoInstantWriter.Write(end, values.PerformedPrecision, span[position..]);
            Append(PerformedPeriodTail, span, ref position);
        }
        else
        {
            Append(PerformedDateTimeOpen, span, ref position);
            position += IsoInstantWriter.Write(values.PerformedStart, values.PerformedPrecision, span[position..]);
            Append(PerformedDateTimeTail, span, ref position);
        }

        if (values.BodySite is { } bodySite)
        {
            Append(BodySiteOpen, span, ref position);
            AppendSnomedConcept(bodySite, span, ref position);
            Append(BodySiteClose, span, ref position);
        }

        Append(Tail, span, ref position);
        output.Advance(position);
    }

    private static void AppendSnomedConcept(CodedValue concept, Span<byte> destination, ref int position)
    {
        Append(SnomedConceptOpen, destination, ref position);
        AppendString(concept.Code, destination, ref position);
        Append(ConceptAfterCode, destination, ref position);
        AppendString(concept.Display, destination, ref position);
        Append(ConceptClose, destination, ref position);
    }

    // The names are constants at the call site, so sizing allocates nothing.
    private static int SnomedConceptLength(CodedValue concept, string codeName, string displayName) =>
        SnomedConceptOpen.Length + SlotLength(concept.Code, codeName) + ConceptAfterCode.Length
        + SlotLength(concept.Display, displayName) + ConceptClose.Length;

    // Mirrors Write branch for branch, so the requested span always covers every byte written.
    private int MaxLength(in ProcedureValues values)
    {
        int length = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + _code.MaxLength(values.Code, values.Display, values.System)
            + SlotLength(values.PatientId)
            + SlotLength(values.EncounterId)
            + (values.Category is { } category
                ? CategoryKey.Length + SnomedConceptLength(
                    category, $"{nameof(values)}.{nameof(values.Category)}.{nameof(CodedValue.Code)}", $"{nameof(values)}.{nameof(values.Category)}.{nameof(CodedValue.Display)}")
                : 0)
            + (values.BodySite is { } bodySite
                ? BodySiteOpen.Length + SnomedConceptLength(
                    bodySite, $"{nameof(values)}.{nameof(values.BodySite)}.{nameof(CodedValue.Code)}", $"{nameof(values)}.{nameof(values.BodySite)}.{nameof(CodedValue.Display)}")
                    + BodySiteClose.Length
                : 0);

        return length + (values.PerformedEnd.HasValue
            ? PerformedPeriodOpen.Length + PeriodEndOpen.Length + IsoInstantWriter.SecondLength + PerformedPeriodTail.Length
            : PerformedDateTimeOpen.Length + PerformedDateTimeTail.Length);
    }
}
