// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using Ignixa.FhirFakes.Cohort.Primitives;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes a datetime-valued charting observation as one compact JSON object (no trailing newline) by copying precompiled
/// UTF-8 template segments and filling typed slots between them, in FHIR R4 element order: <c>resourceType, id,
/// meta{profile}, identifier[{system,value}], status, category[{coding[{system, code, display}]}], code{coding[{system, code,
/// display}]}, subject, encounter, effectiveDateTime, issued?, valueDateTime</c>, the code in its catalog entry's system
/// or, when the entry names none, the shape's. Stateless after construction, so one instance is thread-safe.
/// </summary>
internal sealed class DatetimeObservationEmitter
{
    private readonly byte[] _afterId;
    private readonly byte[] _afterIdentifierValue;
    private readonly byte[] _beforeCode;
    private readonly int _fixedLength;

    public DatetimeObservationEmitter(ChartShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);

        _afterId = BuildIdentityPrefix(shape.Profile, shape.IdentifierSystem);
        _afterIdentifierValue = ObservationTemplate.BuildAfterIdentifierValue(shape.Category, shape.CodeSystem);
        _beforeCode = ObservationTemplate.BuildBeforeCode(shape.Category);
        _fixedLength = ObservationTemplate.Head.Length + _afterId.Length + _afterIdentifierValue.Length
            + ObservationTemplate.AfterCode.Length + ObservationTemplate.AfterDisplay.Length
            + AfterPatient.Length + AfterEncounter.Length + ValueOpen.Length + Tail.Length
            + (2 * IsoInstantWriter.SecondLength) + Quote.Length;
    }

    private static ReadOnlySpan<byte> AfterPatient => "\"},\"encounter\":{\"reference\":\"Encounter/"u8;

    private static ReadOnlySpan<byte> AfterEncounter => "\"},\"effectiveDateTime\":\""u8;

    private static ReadOnlySpan<byte> Quote => "\""u8;

    private static ReadOnlySpan<byte> ValueOpen => ",\"valueDateTime\":\""u8;

    private static ReadOnlySpan<byte> Tail => "\"}"u8;

    /// <exception cref="ArgumentException">A string value is empty.</exception>
    public void Write(in DatetimeObservationValues values, IBufferWriter<byte> output)
    {
        int maxLength = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + ObservationTemplate.SystemSlotLength(values.System)
            + SlotLength(values.Code)
            + SlotLength(values.Display)
            + SlotLength(values.PatientId)
            + SlotLength(values.EncounterId)
            + (values.IssuedEpoch.HasValue ? ObservationTemplate.IssuedLength : 0);
        Span<byte> span = output.GetSpan(maxLength);

        int position = 0;
        Append(ObservationTemplate.Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_afterId, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        ObservationTemplate.AppendBeforeCodeSlot(_afterIdentifierValue, _beforeCode, values.System, span, ref position);
        AppendString(values.Code, span, ref position);
        Append(ObservationTemplate.AfterCode, span, ref position);
        AppendString(values.Display, span, ref position);
        Append(ObservationTemplate.AfterDisplay, span, ref position);
        AppendString(values.PatientId, span, ref position);
        Append(AfterPatient, span, ref position);
        AppendString(values.EncounterId, span, ref position);
        Append(AfterEncounter, span, ref position);
        position += IsoInstantWriter.Write(values.EffectiveEpoch, TimePrecision.Second, span[position..]);
        Append(Quote, span, ref position);
        ObservationTemplate.AppendIssued(values.IssuedEpoch, span, ref position);
        Append(ValueOpen, span, ref position);
        position += IsoInstantWriter.Write(values.ValueEpoch, TimePrecision.Second, span[position..]);
        Append(Tail, span, ref position);

        output.Advance(position);
    }
}
