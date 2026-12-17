// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using Ignixa.FhirFakes.Cohort.Primitives;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes a completed medication order as one compact JSON object (no trailing newline) by copying precompiled UTF-8
/// template segments and filling typed slots between them, in FHIR R4 element order:
/// <c>resourceType, id, meta{profile}, identifier[{system,value}], status "completed", intent "order",
/// medicationReference{reference} | medicationCodeableConcept{coding[{system, code}]} (or {text} without a code),
/// subject{reference}, encounter{reference}, authoredOn, dosageInstruction[1] (with a dosage),
/// dispenseRequest{validityPeriod{start, end}} (with a validity end)</c>. Stateless after construction, so one instance is
/// thread-safe.
/// </summary>
internal sealed class MedicationRequestEmitter
{
    private readonly byte[] _afterId;
    private readonly CodeableConceptTemplate _medication = new(MedicationConcept.RxNorm, localSystem: null, display: false);
    private readonly int _fixedLength;

    public MedicationRequestEmitter(string profile, string identifierSystem)
    {
        _afterId = BuildIdentityPrefix(profile, identifierSystem);
        _fixedLength = Head.Length + _afterId.Length + IdentifierClose.Length + AfterMeta.Length + Math.Max(ReferenceOpen.Length + ReferenceClose.Length, ConceptOpen.Length)
            + AfterMedication.Length + AfterPatient.Length + AfterEncounter.Length + IsoInstantWriter.SecondLength + AuthoredClose.Length + Tail.Length;
    }

    private static ReadOnlySpan<byte> Head => "{\"resourceType\":\"MedicationRequest\",\"id\":\""u8;

    private static ReadOnlySpan<byte> AfterMeta => ",\"status\":\"completed\",\"intent\":\"order\","u8;

    private static ReadOnlySpan<byte> ReferenceOpen => "\"medicationReference\":{\"reference\":\"Medication/"u8;

    private static ReadOnlySpan<byte> ReferenceClose => "\"}"u8;

    private static ReadOnlySpan<byte> ConceptOpen => "\"medicationCodeableConcept\":"u8;

    private static ReadOnlySpan<byte> AfterMedication => ",\"subject\":{\"reference\":\"Patient/"u8;

    private static ReadOnlySpan<byte> AfterPatient => "\"},\"encounter\":{\"reference\":\"Encounter/"u8;

    private static ReadOnlySpan<byte> AfterEncounter => "\"},\"authoredOn\":\""u8;

    private static ReadOnlySpan<byte> AuthoredClose => "\""u8;

    private static ReadOnlySpan<byte> InstructionOpen => ",\"dosageInstruction\":["u8;

    private static ReadOnlySpan<byte> InstructionClose => "]"u8;

    private static ReadOnlySpan<byte> ValidityOpen => ",\"dispenseRequest\":{\"validityPeriod\":{\"start\":\""u8;

    private static ReadOnlySpan<byte> ValidityEndOpen => "\",\"end\":\""u8;

    private static ReadOnlySpan<byte> ValidityClose => "\"}}"u8;

    private static ReadOnlySpan<byte> Tail => "}"u8;

    /// <exception cref="ArgumentException">A string value is empty, or the validity ends before the order.</exception>
    public void Write(in MedicationRequestValues values, IBufferWriter<byte> output)
    {
        if (values.ValidityEnd < values.AuthoredOn)
        {
            throw new ArgumentException(
                $"MedicationRequest '{values.Id}' is valid until ({values.ValidityEnd}) before it is authored ({values.AuthoredOn}).",
                $"{nameof(values)}.{nameof(values.ValidityEnd)}");
        }

        Span<byte> span = output.GetSpan(MaxLength(in values));

        int position = 0;
        Append(Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_afterId, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        Append(IdentifierClose, span, ref position);
        Append(AfterMeta, span, ref position);
        if (values.MedicationId is { } medication)
        {
            Append(ReferenceOpen, span, ref position);
            AppendString(medication, span, ref position);
            Append(ReferenceClose, span, ref position);
        }
        else
        {
            Append(ConceptOpen, span, ref position);
            _medication.Write(CodeForm.Standard, values.Medication.Code, values.Medication.Display, values.Medication.System, span, ref position);
        }

        Append(AfterMedication, span, ref position);
        AppendString(values.PatientId, span, ref position);
        Append(AfterPatient, span, ref position);
        AppendString(values.EncounterId, span, ref position);
        Append(AfterEncounter, span, ref position);
        position += IsoInstantWriter.Write(values.AuthoredOn, values.AuthoredPrecision, span[position..]);
        Append(AuthoredClose, span, ref position);
        if (values.Dosage is { } dosage)
        {
            Append(InstructionOpen, span, ref position);
            Append(dosage.RequestInstruction(values.DosageParts), span, ref position);
            Append(InstructionClose, span, ref position);
        }

        if (values.ValidityEnd is { } end)
        {
            Append(ValidityOpen, span, ref position);
            position += IsoInstantWriter.Write(values.AuthoredOn, TimePrecision.Second, span[position..]);
            Append(ValidityEndOpen, span, ref position);
            position += IsoInstantWriter.Write(end, TimePrecision.Second, span[position..]);
            Append(ValidityClose, span, ref position);
        }

        Append(Tail, span, ref position);

        output.Advance(position);
    }

    // Mirrors Write branch for branch, so the requested span always covers every byte written.
    private int MaxLength(in MedicationRequestValues values)
    {
        int length = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + (values.MedicationId is { } medication
                ? SlotLength(medication, $"{nameof(values)}.{nameof(values.MedicationId)}")
                : _medication.MaxLength(values.Medication.Code, values.Medication.Display, values.Medication.System))
            + SlotLength(values.PatientId)
            + SlotLength(values.EncounterId);
        if (values.Dosage is { } dosage)
        {
            length += InstructionOpen.Length + dosage.RequestInstruction(values.DosageParts).Length + InstructionClose.Length;
        }

        return values.ValidityEnd.HasValue
            ? length + ValidityOpen.Length + IsoInstantWriter.SecondLength + ValidityEndOpen.Length + IsoInstantWriter.SecondLength + ValidityClose.Length
            : length;
    }
}
