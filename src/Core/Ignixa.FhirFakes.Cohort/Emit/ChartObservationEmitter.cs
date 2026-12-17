// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using Ignixa.FhirFakes.Cohort.Primitives;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes a charting observation (ICU chart, ICU output, ED triage, ED vital signs; told apart by the shape's profile and
/// category) as one compact JSON object (no trailing newline) by copying precompiled UTF-8 template segments and filling
/// typed slots between them, in FHIR R4 element order: <c>resourceType, id, meta{profile}, identifier[{system,value}],
/// status, category[{coding[{system, code, display}]}], code{coding[{system, code, display}]}, subject, encounter,
/// effectiveDateTime, issued?, valueQuantity{value, unit?, system?, code?} | valueString | dataAbsentReason,
/// referenceRange?[{low?, high?}]</c>, the reference bounds in the value's unit (<see cref="QuantityTemplate"/>). A code is
/// written in its catalog entry's system, or in the shape's when the entry names none. Shape canonicals are escaped once
/// at construction. Stateless after construction, so one instance is thread-safe.
/// </summary>
internal sealed class ChartObservationEmitter
{
    private readonly byte[] _afterId;

    // Indexed by whether the status is corrected: in the shape's code system, and up to the code element for an entry's own.
    private readonly byte[][] _afterIdentifierValue;
    private readonly byte[][] _beforeCode;
    private readonly int _fixedLength;

    /// <exception cref="ArgumentException">A canonical is empty, or the category is not an observation-category code.</exception>
    public ChartObservationEmitter(ChartShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);

        _afterId = BuildIdentityPrefix(shape.Profile, shape.IdentifierSystem);
        _afterIdentifierValue =
        [
            ObservationTemplate.BuildAfterIdentifierValue(shape.Category, shape.CodeSystem),
            ObservationTemplate.BuildAfterIdentifierValue(shape.Category, shape.CodeSystem, corrected: true),
        ];
        _beforeCode = [ObservationTemplate.BuildBeforeCode(shape.Category), ObservationTemplate.BuildBeforeCode(shape.Category, corrected: true)];

        _fixedLength = ObservationTemplate.Head.Length + _afterId.Length + _afterIdentifierValue.Max(segment => segment.Length)
            + ObservationTemplate.AfterCode.Length + ObservationTemplate.AfterDisplay.Length
            + AfterPatient.Length + AfterEncounter.Length + IsoInstantWriter.SecondLength + Quote.Length + Tail.Length;
    }

    private static ReadOnlySpan<byte> AfterPatient => "\"},\"encounter\":{\"reference\":\"Encounter/"u8;

    private static ReadOnlySpan<byte> AfterEncounter => "\"},\"effectiveDateTime\":\""u8;

    private static ReadOnlySpan<byte> Quote => "\""u8;

    private static ReadOnlySpan<byte> ValueQuantityKey => ",\"valueQuantity\":"u8;

    private static ReadOnlySpan<byte> ValueStringOpen => ",\"valueString\":\""u8;

    private static ReadOnlySpan<byte> Tail => "}"u8;

    /// <exception cref="ArgumentException">Not exactly one of <see cref="ChartObservationValues.Value"/>,
    /// <see cref="ChartObservationValues.ValueString"/> and <see cref="ChartObservationValues.DataAbsentReason"/> is set, or
    /// a string value is empty.</exception>
    public void Write(in ChartObservationValues values, IBufferWriter<byte> output)
    {
        Span<byte> span = output.GetSpan(MaxLength(in values));

        int position = 0;
        Append(ObservationTemplate.Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_afterId, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        int status = values.Corrected ? 1 : 0;
        ObservationTemplate.AppendBeforeCodeSlot(_afterIdentifierValue[status], _beforeCode[status], values.System, span, ref position);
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

        if (values.Value is { } value)
        {
            Append(ValueQuantityKey, span, ref position);
            QuantityTemplate.AppendQuantity(value, values.Unit, values.UnitCode, span, ref position);
        }
        else if (values.ValueString is { } text)
        {
            Append(ValueStringOpen, span, ref position);
            AppendString(text, span, ref position);
            Append(Quote, span, ref position);
        }
        else
        {
            ObservationTemplate.AppendDataAbsentReason(values.DataAbsentReason!.Value, span, ref position);
        }

        QuantityTemplate.AppendRange(values.ReferenceLow, values.ReferenceHigh, values.Unit, values.UnitCode, span, ref position);
        Append(Tail, span, ref position);

        output.Advance(position);
    }

    // Validates the row and mirrors Write branch for branch, so the requested span always covers every byte written.
    private int MaxLength(in ChartObservationValues values)
    {
        int forms = (values.Value.HasValue ? 1 : 0) + (values.ValueString is null ? 0 : 1) + (values.DataAbsentReason.HasValue ? 1 : 0);
        if (forms != 1)
        {
            throw new ArgumentException(
                $"Chart observation '{values.Id}' must have exactly one of {nameof(values.Value)}, {nameof(values.ValueString)} and {nameof(values.DataAbsentReason)}.",
                nameof(values));
        }

        int quantityLength = QuantityTemplate.MaxLength(values.Unit, values.UnitCode);
        int length = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + ObservationTemplate.SystemSlotLength(values.System)
            + SlotLength(values.Code)
            + SlotLength(values.Display)
            + SlotLength(values.PatientId)
            + SlotLength(values.EncounterId)
            + (values.IssuedEpoch.HasValue ? ObservationTemplate.IssuedLength : 0)
            + QuantityTemplate.RangeMaxLength(values.ReferenceLow.HasValue, values.ReferenceHigh.HasValue, quantityLength);

        if (values.Value.HasValue)
        {
            return length + ValueQuantityKey.Length + quantityLength;
        }

        return values.ValueString is { } text
            ? length + ValueStringOpen.Length + SlotLength(text, $"{nameof(values)}.{nameof(values.ValueString)}") + Quote.Length
            : length + ObservationTemplate.DataAbsentReasonLength(
                values.DataAbsentReason!.Value,
                $"{nameof(values)}.{nameof(values.DataAbsentReason)}.{nameof(CodedValue.Code)}",
                $"{nameof(values)}.{nameof(values.DataAbsentReason)}.{nameof(CodedValue.Display)}");
    }
}
