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
/// Writes a final (or corrected) laboratory-category microbiology observation as one compact JSON object (no trailing
/// newline) by copying precompiled UTF-8 template segments and filling typed slots between them, in FHIR R4 element order:
/// <c>resourceType, id, meta{profile}, text?{status, div}, identifier[{system,value}], status, category[{coding[{system,
/// code, display}]}], code{coding[{system LOINC, code, display}]}, subject, encounter, effectiveDateTime,
/// valueCodeableConcept{coding[{system SNOMED CT, code, display}]} | valueQuantity?{value, comparator?, unit, system, code}
/// interpretation[{coding[{system v3-ObservationInterpretation, code, display}]}], specimen, hasMember?[{reference}],
/// derivedFrom?[{reference}]</c>. One emitter
/// serves cultures, organisms and susceptibilities, told apart by profile. A catalog code (the code, and an organism's
/// value) is written in its catalog entry's system when the entry names one. Stateless after construction, so one instance
/// is thread-safe.
/// </summary>
internal sealed class MicrobiologyObservationEmitter
{
    private const string Loinc = CodeSystems.Loinc;

    // A minimum inhibitory concentration's unit, as UCUM text and code.
    private const string MicUnit = "ug/mL";

    // Indexed by whether the result carries the boilerplate narrative, and by whether its status is corrected (in LOINC,
    // and up to the code element for an entry's own system).
    private readonly byte[][] _afterId;
    private readonly byte[][] _afterIdentifierValue;
    private readonly byte[][] _beforeCode;
    private readonly int _fixedLength;

    public MicrobiologyObservationEmitter(string profile, string identifierSystem)
    {
        _afterId = [BuildIdentityPrefix(profile, identifierSystem), BuildIdentityPrefix(profile, identifierSystem, ObservationTemplate.BoilerplateNarrativeDiv)];
        _afterIdentifierValue =
        [
            ObservationTemplate.BuildAfterIdentifierValue("laboratory", Loinc),
            ObservationTemplate.BuildAfterIdentifierValue("laboratory", Loinc, corrected: true),
        ];
        _beforeCode = [ObservationTemplate.BuildBeforeCode("laboratory"), ObservationTemplate.BuildBeforeCode("laboratory", corrected: true)];
        _fixedLength = ObservationTemplate.Head.Length + _afterId.Max(segment => segment.Length) + _afterIdentifierValue.Max(segment => segment.Length)
            + ObservationTemplate.AfterCode.Length + ObservationTemplate.AfterDisplay.Length + AfterPatient.Length + AfterEncounter.Length + IsoInstantWriter.SecondLength
            + SpecimenOpen.Length + SpecimenClose.Length + Tail.Length;
    }

    private static ReadOnlySpan<byte> AfterPatient => "\"},\"encounter\":{\"reference\":\"Encounter/"u8;

    private static ReadOnlySpan<byte> AfterEncounter => "\"},\"effectiveDateTime\":\""u8;

    private static readonly byte[] ValueOpen = Encoding.UTF8.GetBytes(
        $"\",\"valueCodeableConcept\":{{\"coding\":[{{\"system\":\"{CodeSystems.SnomedCt}\",\"code\":\"");

    private static ReadOnlySpan<byte> ValueSystemOpen => "\",\"valueCodeableConcept\":{\"coding\":[{\"system\":\""u8;

    private static ReadOnlySpan<byte> ValueAfterSystem => "\",\"code\":\""u8;

    private static ReadOnlySpan<byte> ValueClose => "\"}]}"u8;

    private static ReadOnlySpan<byte> InterpretationOpen =>
        "\",\"interpretation\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/v3-ObservationInterpretation\",\"code\":\""u8;

    private static ReadOnlySpan<byte> InterpretationClose => "\"}]}]"u8;

    private static ReadOnlySpan<byte> SpecimenOpen => ",\"specimen\":{\"reference\":\"Specimen/"u8;

    private static ReadOnlySpan<byte> SpecimenClose => "\"}"u8;

    private static ReadOnlySpan<byte> MicOpen => "\",\"valueQuantity\":"u8;

    private static ReadOnlySpan<byte> InterpretationAfterMic =>
        ",\"interpretation\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/v3-ObservationInterpretation\",\"code\":\""u8;

    private static ReadOnlySpan<byte> HasMemberOpen => ",\"hasMember\":["u8;

    private static ReadOnlySpan<byte> MemberOpen => "{\"reference\":\"Observation/"u8;

    private static ReadOnlySpan<byte> MemberSeparator => "\"},"u8;

    private static ReadOnlySpan<byte> HasMemberClose => "\"}]"u8;

    private static ReadOnlySpan<byte> DerivedFromOpen => ",\"derivedFrom\":[{\"reference\":\"Observation/"u8;

    private static ReadOnlySpan<byte> DerivedFromClose => "\"}]"u8;

    private static ReadOnlySpan<byte> Tail => "}"u8;

    /// <exception cref="ArgumentException">Both or neither of <see cref="MicrobiologyObservationValues.Value"/> and
    /// <see cref="MicrobiologyObservationValues.Interpretation"/> are set, or a string value is empty.</exception>
    public void Write(in MicrobiologyObservationValues values, IBufferWriter<byte> output)
    {
        if (values.Value.HasValue == values.Interpretation.HasValue || (values.Value.HasValue && values.Mic.HasValue))
        {
            throw new ArgumentException(
                $"Microbiology observation '{values.Id}' must have exactly one of {nameof(values.Value)} and {nameof(values.Interpretation)}, and a {nameof(values.Mic)} only beside an {nameof(values.Interpretation)}.",
                nameof(values));
        }

        Span<byte> span = output.GetSpan(MaxLength(in values));

        int position = 0;
        Append(ObservationTemplate.Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_afterId[values.Narrative ? 1 : 0], span, ref position);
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

        if (values.Value is { System: { } valueSystem } systemValue)
        {
            Append(ValueSystemOpen, span, ref position);
            AppendString(valueSystem, span, ref position);
            AppendCoding(ValueAfterSystem, systemValue, ValueClose, span, ref position);
        }
        else if (values.Value is { } value)
        {
            AppendCoding(ValueOpen, value, ValueClose, span, ref position);
        }
        else if (values.Mic is { } mic)
        {
            Append(MicOpen, span, ref position);
            QuantityTemplate.AppendQuantity(mic.Value, MicUnit, MicUnit, span, ref position, mic.Comparator);
            AppendCoding(InterpretationAfterMic, values.Interpretation!.Value, InterpretationClose, span, ref position);
        }
        else
        {
            AppendCoding(InterpretationOpen, values.Interpretation!.Value, InterpretationClose, span, ref position);
        }

        Append(SpecimenOpen, span, ref position);
        AppendString(values.SpecimenId, span, ref position);
        Append(SpecimenClose, span, ref position);

        if (values.MemberIds is { Count: > 0 } members)
        {
            Append(HasMemberOpen, span, ref position);
            for (int i = 0; i < members.Count; i++)
            {
                Append(MemberOpen, span, ref position);
                AppendString(members[i], span, ref position);
                Append(i == members.Count - 1 ? HasMemberClose : MemberSeparator, span, ref position);
            }
        }

        if (values.DerivedFromId is { } derivedFrom)
        {
            Append(DerivedFromOpen, span, ref position);
            AppendString(derivedFrom, span, ref position);
            Append(DerivedFromClose, span, ref position);
        }

        Append(Tail, span, ref position);

        output.Advance(position);
    }

    private static void AppendCoding(ReadOnlySpan<byte> open, CodedValue coding, ReadOnlySpan<byte> close, Span<byte> destination, ref int position)
    {
        Append(open, destination, ref position);
        AppendString(coding.Code, destination, ref position);
        Append(ObservationTemplate.AfterCode, destination, ref position);
        AppendString(coding.Display, destination, ref position);
        Append(close, destination, ref position);
    }

    // Mirrors Write branch for branch, so the requested span always covers every byte written.
    private int MaxLength(in MicrobiologyObservationValues values)
    {
        int length = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + ObservationTemplate.SystemSlotLength(values.System)
            + SlotLength(values.Code)
            + SlotLength(values.Display)
            + SlotLength(values.PatientId)
            + SlotLength(values.EncounterId)
            + SlotLength(values.SpecimenId);

        if (values.Value is { } value)
        {
            length += (value.System is null ? ValueOpen.Length : ValueSystemOpen.Length + SlotLength(value.System, $"{nameof(values)}.{nameof(values.Value)}.{nameof(value.System)}") + ValueAfterSystem.Length)
                + ObservationTemplate.AfterCode.Length + ValueClose.Length
                + SlotLength(value.Code, $"{nameof(values)}.{nameof(values.Value)}.{nameof(value.Code)}")
                + SlotLength(value.Display, $"{nameof(values)}.{nameof(values.Value)}.{nameof(value.Display)}");
        }
        else
        {
            CodedValue interpretation = values.Interpretation!.Value;
            length += (values.Mic is { } mic
                    ? MicOpen.Length + QuantityTemplate.MaxLength(MicUnit, MicUnit, mic.Comparator, comparatorName: $"{nameof(values)}.{nameof(values.Mic)}.{nameof(mic.Comparator)}") + InterpretationAfterMic.Length
                    : InterpretationOpen.Length)
                + ObservationTemplate.AfterCode.Length + InterpretationClose.Length
                + SlotLength(interpretation.Code, $"{nameof(values)}.{nameof(values.Interpretation)}.{nameof(interpretation.Code)}")
                + SlotLength(interpretation.Display, $"{nameof(values)}.{nameof(values.Interpretation)}.{nameof(interpretation.Display)}");
        }

        if (values.MemberIds is { Count: > 0 } members)
        {
            length += HasMemberOpen.Length;
            foreach (string member in members)
            {
                length += MemberOpen.Length + SlotLength(member, $"{nameof(values)}.{nameof(values.MemberIds)}") + MemberSeparator.Length;
            }
        }

        return values.DerivedFromId is { } derivedFrom
            ? length + DerivedFromOpen.Length + SlotLength(derivedFrom, $"{nameof(values)}.{nameof(values.DerivedFromId)}") + DerivedFromClose.Length
            : length;
    }
}
