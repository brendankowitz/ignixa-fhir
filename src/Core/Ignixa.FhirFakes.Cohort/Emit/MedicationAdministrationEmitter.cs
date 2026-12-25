// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using Ignixa.FhirFakes.Cohort.Primitives;
using static Ignixa.FhirFakes.Cohort.Emit.TemplateWriter;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes a completed medication administration as one compact JSON object (no trailing newline) by copying precompiled
/// UTF-8 template segments and filling typed slots between them, in FHIR R4 element order:
/// <c>resourceType, id, meta{profile}, identifier[{system,value}], status "completed", category (ICU: inpatient),
/// medicationCodeableConcept{coding[{system, code, display (ICU)}]} (or {text} without a code), subject{reference},
/// context{reference}, effectiveDateTime | effectivePeriod{start,end}, request{reference} (when carrying out an order),
/// dosage (with a dosage: a ward's <see cref="DosageTemplate.AdministrationDosage"/>, an ICU's
/// <see cref="DosageTemplate.IcuAdministrationDosage"/>)</c>. Stateless after construction, so one instance is thread-safe.
/// </summary>
internal sealed class MedicationAdministrationEmitter
{
    private readonly byte[] _afterId;
    private readonly bool _icu;
    private readonly CodeableConceptTemplate _medication;
    private readonly int _fixedLength;

    /// <param name="profile">The administration profile.</param>
    /// <param name="identifierSystem">The administration identifier system.</param>
    /// <param name="icu">Whether the administrations are an ICU's: categorised inpatient, their coding displayed, and their
    /// dosage the ICU form.</param>
    public MedicationAdministrationEmitter(string profile, string identifierSystem, bool icu)
    {
        _afterId = BuildIdentityPrefix(profile, identifierSystem);
        _icu = icu;
        _medication = new CodeableConceptTemplate(MedicationConcept.RxNorm, localSystem: null, display: icu);
        _fixedLength = Head.Length + _afterId.Length + IdentifierClose.Length + AfterMeta.Length + (icu ? Category.Length : 0) + MedicationOpen.Length
            + AfterMedication.Length + AfterPatient.Length + IsoInstantWriter.SecondLength + Tail.Length;
    }

    private static ReadOnlySpan<byte> Head => "{\"resourceType\":\"MedicationAdministration\",\"id\":\""u8;

    private static ReadOnlySpan<byte> AfterMeta => ",\"status\":\"completed\","u8;

    private static ReadOnlySpan<byte> Category =>
        "\"category\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/medication-admin-category\",\"code\":\"inpatient\"}]},"u8;

    private static ReadOnlySpan<byte> MedicationOpen => "\"medicationCodeableConcept\":"u8;

    private static ReadOnlySpan<byte> AfterMedication => ",\"subject\":{\"reference\":\"Patient/"u8;

    private static ReadOnlySpan<byte> AfterPatient => "\"},\"context\":{\"reference\":\"Encounter/"u8;

    private static ReadOnlySpan<byte> DateTimeOpen => "\"},\"effectiveDateTime\":\""u8;

    private static ReadOnlySpan<byte> DateTimeClose => "\""u8;

    private static ReadOnlySpan<byte> PeriodOpen => "\"},\"effectivePeriod\":{\"start\":\""u8;

    private static ReadOnlySpan<byte> PeriodEndOpen => "\",\"end\":\""u8;

    private static ReadOnlySpan<byte> PeriodClose => "\"}"u8;

    private static ReadOnlySpan<byte> RequestOpen => ",\"request\":{\"reference\":\"MedicationRequest/"u8;

    private static ReadOnlySpan<byte> RequestClose => "\"}"u8;

    private static ReadOnlySpan<byte> DosageOpen => ",\"dosage\":"u8;

    private static ReadOnlySpan<byte> Tail => "}"u8;

    /// <exception cref="ArgumentException">The effective period ends before it starts, or a string value is empty.</exception>
    public void Write(in MedicationAdministrationValues values, IBufferWriter<byte> output)
    {
        if (values.EffectiveEnd < values.EffectiveStart)
        {
            throw new ArgumentException(
                $"MedicationAdministration '{values.Id}' ends ({values.EffectiveEnd}) before it starts ({values.EffectiveStart}).",
                $"{nameof(values)}.{nameof(values.EffectiveEnd)}");
        }

        Span<byte> span = output.GetSpan(MaxLength(in values));

        int position = 0;
        Append(Head, span, ref position);
        AppendString(values.Id, span, ref position);
        Append(_afterId, span, ref position);
        AppendString(values.IdentifierValue, span, ref position);
        Append(IdentifierClose, span, ref position);
        Append(AfterMeta, span, ref position);
        if (_icu)
        {
            Append(Category, span, ref position);
        }

        Append(MedicationOpen, span, ref position);
        _medication.Write(CodeForm.Standard, values.Medication.Code, values.Medication.Display, values.Medication.System, span, ref position);
        Append(AfterMedication, span, ref position);
        AppendString(values.PatientId, span, ref position);
        Append(AfterPatient, span, ref position);
        AppendString(values.EncounterId, span, ref position);

        if (values.EffectiveEnd is { } end)
        {
            Append(PeriodOpen, span, ref position);
            position += IsoInstantWriter.Write(values.EffectiveStart, values.EffectivePrecision, span[position..]);
            Append(PeriodEndOpen, span, ref position);
            position += IsoInstantWriter.Write(end, values.EffectivePrecision, span[position..]);
            Append(PeriodClose, span, ref position);
        }
        else
        {
            Append(DateTimeOpen, span, ref position);
            position += IsoInstantWriter.Write(values.EffectiveStart, values.EffectivePrecision, span[position..]);
            Append(DateTimeClose, span, ref position);
        }

        if (values.RequestId is { } request)
        {
            Append(RequestOpen, span, ref position);
            AppendString(request, span, ref position);
            Append(RequestClose, span, ref position);
        }

        if (values.Dosage is { } dosage)
        {
            Append(DosageOpen, span, ref position);
            if (_icu && values.DoseGiven is { } dose)
            {
                dosage.AppendIcuAdministrationDosage(dose, span, ref position);
            }
            else
            {
                Append(DosageOf(dosage), span, ref position);
            }
        }

        Append(Tail, span, ref position);

        output.Advance(position);
    }

    private ReadOnlySpan<byte> DosageOf(DosageTemplate dosage) => _icu ? dosage.IcuAdministrationDosage : dosage.AdministrationDosage;

    // Mirrors Write branch for branch, so the requested span always covers every byte written.
    private int MaxLength(in MedicationAdministrationValues values)
    {
        int length = _fixedLength
            + SlotLength(values.Id)
            + SlotLength(values.IdentifierValue)
            + _medication.MaxLength(values.Medication.Code, values.Medication.Display, values.Medication.System)
            + SlotLength(values.PatientId)
            + SlotLength(values.EncounterId);

        length += values.EffectiveEnd.HasValue
            ? PeriodOpen.Length + PeriodEndOpen.Length + IsoInstantWriter.SecondLength + PeriodClose.Length
            : DateTimeOpen.Length + DateTimeClose.Length;

        if (values.Dosage is { } dosage)
        {
            length += DosageOpen.Length + (_icu && values.DoseGiven.HasValue ? dosage.IcuAdministrationDosageMaxLength : DosageOf(dosage).Length);
        }

        return values.RequestId is { } request
            ? length + RequestOpen.Length + SlotLength(request, $"{nameof(values)}.{nameof(values.RequestId)}") + RequestClose.Length
            : length;
    }
}
