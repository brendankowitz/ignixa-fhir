// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using Ignixa.FhirFakes.Cohort.Primitives;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes an active medication statement as one compact JSON object (no trailing newline) by copying precompiled UTF-8
/// template segments and filling typed slots between them, in FHIR R4 element order:
/// <c>resourceType, id, meta{profile}, identifier[{system,value}], status "active", medicationCodeableConcept{coding[{system RxNorm, code,
/// display}], text} (or {text} alone, see <see cref="CodeForm"/>), subject{reference}, context{reference}, dateAsserted</c>. Stateless
/// after construction, so one instance is thread-safe.
/// </summary>
internal sealed class MedicationStatementEmitter
{
    private readonly byte[] _afterId;
    private readonly CodeableConceptTemplate _medication;
    private readonly int _fixedLength;

    /// <param name="profile">The statement profile.</param>
    /// <param name="identifierSystem">The statement identifier system.</param>
    /// <param name="localCodeSystem">The run's local code system, needed only to write <see cref="CodeForm.LocalSystem"/>.</param>
    public MedicationStatementEmitter(string profile, string identifierSystem, string? localCodeSystem = null)
    {
        _afterId = BuildIdentityPrefix(profile, identifierSystem);
        _medication = new CodeableConceptTemplate(MedicationConcept.RxNorm, localCodeSystem, display: true, text: true);
        _fixedLength = Head.Length + _afterId.Length + IdentifierClose.Length + AfterMeta.Length + AfterMedication.Length + AfterPatient.Length
            + AfterEncounter.Length + IsoInstantWriter.SecondLength + Tail.Length;
    }

    private static ReadOnlySpan<byte> Head => "{\"resourceType\":\"MedicationStatement\",\"id\":\""u8;

    private static ReadOnlySpan<byte> AfterMeta => ",\"status\":\"active\",\"medicationCodeableConcept\":"u8;

    private static ReadOnlySpan<byte> AfterMedication => ",\"subject\":{\"reference\":\"Patient/"u8;

    private static ReadOnlySpan<byte> AfterPatient => "\"},\"context\":{\"reference\":\"Encounter/"u8;

    private static ReadOnlySpan<byte> AfterEncounter => "\"},\"dateAsserted\":\""u8;

    private static ReadOnlySpan<byte> Tail => "\"}"u8;

    /// <exception cref="ArgumentException">A string value is empty, or the code form needs a local system the emitter lacks.</exception>
    public void Write(in MedicationStatementValues values, IBufferWriter<byte> output)
    {
        int maxLength = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + _medication.MaxLength(values.Code, values.Display, values.System)
            + SlotLength(values.PatientId)
            + SlotLength(values.EncounterId);
        Span<byte> span = output.GetSpan(maxLength);

        int position = 0;
        Append(Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_afterId, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        Append(IdentifierClose, span, ref position);
        Append(AfterMeta, span, ref position);
        _medication.Write(values.CodeForm, values.Code, values.Display, values.System, span, ref position);
        Append(AfterMedication, span, ref position);
        AppendString(values.PatientId, span, ref position);
        Append(AfterPatient, span, ref position);
        AppendString(values.EncounterId, span, ref position);
        Append(AfterEncounter, span, ref position);
        position += IsoInstantWriter.Write(values.DateAsserted, values.DateAssertedPrecision, span[position..]);
        Append(Tail, span, ref position);

        output.Advance(position);
    }
}
