// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one completed medication dispense of <see cref="Medication"/>, coded inline.
/// <see cref="AuthorizingPrescriptionId"/> is the MedicationRequest it fills, or <see langword="null"/> for a standalone
/// dispense; <see cref="WhenHandedOver"/> is Unix seconds, written as a US-Eastern local dateTime at
/// <see cref="HandedOverPrecision"/>. <see cref="Dosage"/>, when set, is written as its one dosage instruction, with the
/// maximum dose when <see cref="MaxDose"/>.
/// </summary>
internal readonly record struct MedicationDispenseValues(
    string Id,
    string IdentifierValue,
    MedicationConcept Medication,
    string PatientId,
    string EncounterId,
    string? AuthorizingPrescriptionId,
    long WhenHandedOver,
    TimePrecision HandedOverPrecision = TimePrecision.Second,
    DosageTemplate? Dosage = null,
    bool MaxDose = false);
