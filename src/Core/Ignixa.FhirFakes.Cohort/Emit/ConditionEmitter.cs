// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using Ignixa.FhirFakes.Cohort.Primitives;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes an encounter diagnosis as one compact JSON object (no trailing newline) by copying precompiled UTF-8
/// template segments and filling typed slots between them, in FHIR R4 element order:
/// <c>resourceType, id, meta{profile}, identifier[{system,value}], category[{coding[{condition-category
/// encounter-diagnosis, display}]}], code{coding[{system,code,display}]} (or code{text}, see <see cref="CodeForm"/>),
/// subject{reference}, encounter{reference}, recordedDate?</c> (<c>recordedDate</c> only when <see cref="ConditionValues.RecordedEpoch"/> is
/// set, to the second). <c>clinicalStatus</c> and <c>verificationStatus</c> are omitted: a
/// coded encounter diagnosis carries neither, and FHIR requires them only for problem-list items. Stateless after
/// construction, so one instance is thread-safe.
/// </summary>
internal sealed class ConditionEmitter
{
    private readonly byte[] _afterId;
    private readonly CodeableConceptTemplate _code;
    private readonly int _fixedLength;

    /// <param name="shape">The kind's canonicals and code system.</param>
    /// <param name="localCodeSystem">The run's local code system, needed only to write <see cref="CodeForm.LocalSystem"/>.</param>
    public ConditionEmitter(ConditionShape shape, string? localCodeSystem = null)
    {
        ArgumentNullException.ThrowIfNull(shape);

        _afterId = BuildIdentityPrefix(shape.Profile, shape.IdentifierSystem);
        _code = new CodeableConceptTemplate(shape.CodeSystem, localCodeSystem);
        _fixedLength = Head.Length + _afterId.Length + AfterIdentifierValue.Length + AfterCode.Length + AfterPatient.Length + Tail.Length;
    }

    private static ReadOnlySpan<byte> Head => "{\"resourceType\":\"Condition\",\"id\":\""u8;

    private static ReadOnlySpan<byte> AfterIdentifierValue =>
        "\"}],\"category\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/condition-category\",\"code\":\"encounter-diagnosis\",\"display\":\"Encounter Diagnosis\"}]}],\"code\":"u8;

    private static ReadOnlySpan<byte> AfterCode => ",\"subject\":{\"reference\":\"Patient/"u8;

    private static ReadOnlySpan<byte> AfterPatient => "\"},\"encounter\":{\"reference\":\"Encounter/"u8;

    private static ReadOnlySpan<byte> Tail => "\"}}"u8;

    private static ReadOnlySpan<byte> RecordedDateOpen => "\"},\"recordedDate\":\""u8;

    private static ReadOnlySpan<byte> RecordedDateTail => "\"}"u8;

    /// <exception cref="ArgumentException">A string value is empty, or the code form needs a local system the emitter lacks.</exception>
    public void Write(in ConditionValues values, IBufferWriter<byte> output)
    {
        int maxLength = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + _code.MaxLength(values.Code, values.Display, values.System)
            + SlotLength(values.PatientId)
            + SlotLength(values.EncounterId)
            + (values.RecordedEpoch.HasValue ? RecordedDateOpen.Length + IsoInstantWriter.SecondLength + RecordedDateTail.Length - Tail.Length : 0);
        Span<byte> span = output.GetSpan(maxLength);

        int position = 0;
        Append(Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_afterId, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        Append(AfterIdentifierValue, span, ref position);
        _code.Write(values.CodeForm, values.Code, values.Display, values.System, span, ref position);
        Append(AfterCode, span, ref position);
        AppendString(values.PatientId, span, ref position);
        Append(AfterPatient, span, ref position);
        AppendString(values.EncounterId, span, ref position);
        if (values.RecordedEpoch is { } recorded)
        {
            Append(RecordedDateOpen, span, ref position);
            position += IsoInstantWriter.Write(recorded, TimePrecision.Second, span[position..]);
            Append(RecordedDateTail, span, ref position);
        }
        else
        {
            Append(Tail, span, ref position);
        }

        output.Advance(position);
    }
}
