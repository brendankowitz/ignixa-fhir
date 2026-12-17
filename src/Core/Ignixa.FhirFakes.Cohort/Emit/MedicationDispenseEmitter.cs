// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using Ignixa.FhirFakes.Cohort.Primitives;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes a completed medication dispense as one compact JSON object (no trailing newline) by copying precompiled UTF-8
/// template segments and filling typed slots between them, in FHIR R4 element order:
/// <c>resourceType, id, meta{profile}, identifier[{system,value}], status "completed",
/// medicationCodeableConcept{coding[{system, code}], text (when the emitter writes medication text)} (or {text} without a
/// code), subject{reference}, context{reference}, authorizingPrescription[{reference}] (when filling an order),
/// whenHandedOver, dosageInstruction[1] (with a dosage)</c>. Stateless after construction, so one instance is thread-safe.
/// </summary>
internal sealed class MedicationDispenseEmitter
{
    private readonly byte[] _afterId;
    private readonly CodeableConceptTemplate _medication;
    private readonly int _fixedLength;

    /// <param name="profile">The dispense profile.</param>
    /// <param name="identifierSystem">The dispense identifier system.</param>
    /// <param name="medicationText">Whether the medication's concept carries its display as <c>text</c> beside its coding.</param>
    public MedicationDispenseEmitter(string profile, string identifierSystem, bool medicationText)
    {
        _afterId = BuildIdentityPrefix(profile, identifierSystem);
        _medication = new CodeableConceptTemplate(MedicationConcept.RxNorm, localSystem: null, display: false, text: medicationText);
        _fixedLength = Head.Length + _afterId.Length + IdentifierClose.Length + AfterMeta.Length + AfterMedication.Length + AfterPatient.Length + HandedOverOpen.Length
            + IsoInstantWriter.SecondLength + HandedOverClose.Length + Tail.Length;
    }

    private static ReadOnlySpan<byte> Head => "{\"resourceType\":\"MedicationDispense\",\"id\":\""u8;

    private static ReadOnlySpan<byte> AfterMeta => ",\"status\":\"completed\",\"medicationCodeableConcept\":"u8;

    private static ReadOnlySpan<byte> AfterMedication => ",\"subject\":{\"reference\":\"Patient/"u8;

    private static ReadOnlySpan<byte> AfterPatient => "\"},\"context\":{\"reference\":\"Encounter/"u8;

    private static ReadOnlySpan<byte> ContextClose => "\"}"u8;

    private static ReadOnlySpan<byte> PrescriptionOpen => "\"},\"authorizingPrescription\":[{\"reference\":\"MedicationRequest/"u8;

    private static ReadOnlySpan<byte> PrescriptionClose => "\"}]"u8;

    private static ReadOnlySpan<byte> HandedOverOpen => ",\"whenHandedOver\":\""u8;

    private static ReadOnlySpan<byte> HandedOverClose => "\""u8;

    private static ReadOnlySpan<byte> InstructionOpen => ",\"dosageInstruction\":["u8;

    private static ReadOnlySpan<byte> InstructionClose => "]"u8;

    private static ReadOnlySpan<byte> Tail => "}"u8;

    /// <exception cref="ArgumentException">A string value is empty.</exception>
    public void Write(in MedicationDispenseValues values, IBufferWriter<byte> output)
    {
        int maxLength = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + _medication.MaxLength(values.Medication.Code, values.Medication.Display, values.Medication.System)
            + SlotLength(values.PatientId)
            + SlotLength(values.EncounterId)
            + (values.AuthorizingPrescriptionId is { } prescription
                ? PrescriptionOpen.Length + SlotLength(prescription, $"{nameof(values)}.{nameof(values.AuthorizingPrescriptionId)}") + PrescriptionClose.Length
                : ContextClose.Length)
            + (values.Dosage is { } instruction ? InstructionOpen.Length + instruction.DispenseInstruction(values.MaxDose).Length + InstructionClose.Length : 0);
        Span<byte> span = output.GetSpan(maxLength);

        int position = 0;
        Append(Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_afterId, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        Append(IdentifierClose, span, ref position);
        Append(AfterMeta, span, ref position);
        _medication.Write(CodeForm.Standard, values.Medication.Code, values.Medication.Display, values.Medication.System, span, ref position);
        Append(AfterMedication, span, ref position);
        AppendString(values.PatientId, span, ref position);
        Append(AfterPatient, span, ref position);
        AppendString(values.EncounterId, span, ref position);
        if (values.AuthorizingPrescriptionId is { } authorizing)
        {
            Append(PrescriptionOpen, span, ref position);
            AppendString(authorizing, span, ref position);
            Append(PrescriptionClose, span, ref position);
        }
        else
        {
            Append(ContextClose, span, ref position);
        }

        Append(HandedOverOpen, span, ref position);
        position += IsoInstantWriter.Write(values.WhenHandedOver, values.HandedOverPrecision, span[position..]);
        Append(HandedOverClose, span, ref position);
        if (values.Dosage is { } dosage)
        {
            Append(InstructionOpen, span, ref position);
            Append(dosage.DispenseInstruction(values.MaxDose), span, ref position);
            Append(InstructionClose, span, ref position);
        }

        Append(Tail, span, ref position);

        output.Advance(position);
    }
}
