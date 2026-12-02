// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using Ignixa.FhirFakes.Cohort.Primitives;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes a lab observation as one compact JSON object (no trailing newline) by copying
/// precompiled UTF-8 template segments and filling typed slots between them. Key order is fixed:
/// <c>resourceType, id, meta, text?, identifier, status, category[{coding[{system, code, display}]}], code, subject,
/// encounter?, specimen, effectiveDateTime, issued?, valueQuantity|valueString|dataAbsentReason, interpretation?,
/// referenceRange?, note?</c>, each quantity <c>{value, unit?, system?, code?}</c> (<see cref="QuantityTemplate"/>); keys
/// marked <c>?</c> are absent when their values are null (a quantity's <c>system</c> and <c>code</c> when it has no UCUM
/// code), as is a missing reference bound. Stateless after construction, so one instance is thread-safe.
/// </summary>
internal sealed class LabObservationEmitter
{
    // Indexed by whether the result carries the boilerplate narrative, and by whether its status is corrected.
    private readonly byte[][] _afterId;
    private readonly byte[][] _afterIdentifierValue;
    private readonly CodeableConceptTemplate _code;
    private readonly int _fixedLength;

    /// <param name="shape">The run's lab canonicals and code systems.</param>
    /// <param name="localCodeSystem">The run's local code system, needed only to write <see cref="CodeForm.LocalSystem"/>.</param>
    public LabObservationEmitter(LabShape shape, string? localCodeSystem = null)
    {
        ArgumentNullException.ThrowIfNull(shape);

        _afterId =
        [
            BuildIdentityPrefix(shape.ObservationProfile, shape.ObservationIdentifierSystem),
            BuildIdentityPrefix(shape.ObservationProfile, shape.ObservationIdentifierSystem, ObservationTemplate.BoilerplateNarrativeDiv),
        ];
        _afterIdentifierValue = [ObservationTemplate.BuildBeforeCode("laboratory"), ObservationTemplate.BuildBeforeCode("laboratory", corrected: true)];
        _code = new CodeableConceptTemplate(shape.ObservationCodeSystem, localCodeSystem);

        _fixedLength = ObservationTemplate.Head.Length + _afterId.Max(segment => segment.Length) + _afterIdentifierValue.Max(segment => segment.Length)
            + ObservationTemplate.AfterCodeElement.Length
            + SpecimenOpen.Length + AfterSpecimen.Length + IsoInstantWriter.SecondLength + Quote.Length + Tail.Length;
    }

    private static ReadOnlySpan<byte> EncounterOpen => "\"},\"encounter\":{\"reference\":\"Encounter/"u8;

    private static ReadOnlySpan<byte> SpecimenOpen => "\"},\"specimen\":{\"reference\":\"Specimen/"u8;

    private static ReadOnlySpan<byte> AfterSpecimen => "\"},\"effectiveDateTime\":\""u8;

    private static ReadOnlySpan<byte> Quote => "\""u8;

    private static ReadOnlySpan<byte> ValueQuantityKey => ",\"valueQuantity\":"u8;

    private static ReadOnlySpan<byte> ValueStringOpen => ",\"valueString\":\""u8;

    private static ReadOnlySpan<byte> InterpretationOpen =>
        ",\"interpretation\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/v3-ObservationInterpretation\",\"code\":\""u8;

    private static ReadOnlySpan<byte> InterpretationClose => "\"}]}]"u8;

    private static ReadOnlySpan<byte> NoteOpen => ",\"note\":[{\"text\":\""u8;

    private static ReadOnlySpan<byte> NoteClose => "\"}]"u8;

    private static ReadOnlySpan<byte> Tail => "}"u8;

    /// <exception cref="ArgumentException">Not exactly one of <see cref="LabObservationValues.Value"/>,
    /// <see cref="LabObservationValues.ValueString"/> and <see cref="LabObservationValues.DataAbsentReason"/> is set, a string
    /// value is empty (absence is null), or the code form needs a local system the emitter lacks.</exception>
    public void Write(in LabObservationValues values, IBufferWriter<byte> output)
    {
        int forms = (values.Value.HasValue ? 1 : 0) + (values.ValueString is null ? 0 : 1) + (values.DataAbsentReason.HasValue ? 1 : 0);
        if (forms != 1)
        {
            throw new ArgumentException(
                $"Lab observation '{values.Id}' must have exactly one of {nameof(values.Value)}, {nameof(values.ValueString)} and {nameof(values.DataAbsentReason)}.",
                nameof(values));
        }

        Span<byte> span = output.GetSpan(MaxLength(in values));

        int position = 0;
        Append(ObservationTemplate.Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_afterId[values.Narrative ? 1 : 0], span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        Append(_afterIdentifierValue[values.Corrected ? 1 : 0], span, ref position);
        _code.Write(values.CodeForm, values.Code, values.Display, values.System, span, ref position);
        Append(ObservationTemplate.AfterCodeElement, span, ref position);
        AppendString(values.PatientId, span, ref position);
        if (values.EncounterId is not null)
        {
            Append(EncounterOpen, span, ref position);
            AppendString(values.EncounterId, span, ref position);
        }

        Append(SpecimenOpen, span, ref position);
        AppendString(values.SpecimenId, span, ref position);
        Append(AfterSpecimen, span, ref position);
        position += IsoInstantWriter.Write(values.EffectiveEpoch, values.EffectivePrecision, span[position..]);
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

        if (values.Interpretation is not null)
        {
            Append(InterpretationOpen, span, ref position);
            AppendString(values.Interpretation, span, ref position);
            Append(InterpretationClose, span, ref position);
        }

        QuantityTemplate.AppendRange(values.ReferenceLow, values.ReferenceHigh, values.Unit, values.UnitCode, span, ref position);

        if (values.Note is not null)
        {
            Append(NoteOpen, span, ref position);
            AppendString(values.Note, span, ref position);
            Append(NoteClose, span, ref position);
        }

        Append(Tail, span, ref position);

        output.Advance(position);
    }

    // Mirrors Write branch for branch, so the requested span always covers every byte written.
    private int MaxLength(in LabObservationValues values)
    {
        // Sized (and so validated) even when no quantity uses the unit, so an empty unit or code never passes silently.
        int quantityLength = QuantityTemplate.MaxLength(values.Unit, values.UnitCode);
        int length = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + _code.MaxLength(values.Code, values.Display, values.System)
            + SlotLength(values.PatientId)
            + SlotLength(values.SpecimenId)
            + (values.IssuedEpoch.HasValue ? ObservationTemplate.IssuedLength : 0)
            + QuantityTemplate.RangeMaxLength(values.ReferenceLow.HasValue, values.ReferenceHigh.HasValue, quantityLength);

        if (values.EncounterId is not null)
        {
            length += EncounterOpen.Length + SlotLength(values.EncounterId);
        }

        if (values.Value.HasValue)
        {
            length += ValueQuantityKey.Length + quantityLength;
        }
        else if (values.ValueString is { } text)
        {
            length += ValueStringOpen.Length + SlotLength(text, $"{nameof(values)}.{nameof(values.ValueString)}") + Quote.Length;
        }
        else
        {
            length += ObservationTemplate.DataAbsentReasonLength(
                values.DataAbsentReason!.Value,
                $"{nameof(values)}.{nameof(values.DataAbsentReason)}.{nameof(CodedValue.Code)}",
                $"{nameof(values)}.{nameof(values.DataAbsentReason)}.{nameof(CodedValue.Display)}");
        }

        if (values.Interpretation is not null)
        {
            length += InterpretationOpen.Length + SlotLength(values.Interpretation) + InterpretationClose.Length;
        }

        if (values.Note is not null)
        {
            length += NoteOpen.Length + SlotLength(values.Note) + NoteClose.Length;
        }

        return length;
    }
}
