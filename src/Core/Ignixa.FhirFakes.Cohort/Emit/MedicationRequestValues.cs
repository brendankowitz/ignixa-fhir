// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one completed medication order. The order names its medication by <see cref="MedicationId"/>,
/// a Medication of the patient's facility catalog, or, when that is null, codes it inline as <see cref="Medication"/>.
/// <see cref="AuthoredOn"/> is Unix seconds, written as a US-Eastern local dateTime at <see cref="AuthoredPrecision"/>.
/// <see cref="Dosage"/>, when set, is written as its one dosage instruction with <see cref="DosageParts"/>; with
/// <see cref="ValidityEnd"/> (not before the order) the dispense request is valid from the order to then, both written to
/// the second.
/// </summary>
internal readonly record struct MedicationRequestValues(
    string Id,
    string IdentifierValue,
    string? MedicationId,
    MedicationConcept Medication,
    string PatientId,
    string EncounterId,
    long AuthoredOn,
    TimePrecision AuthoredPrecision = TimePrecision.Second,
    DosageTemplate? Dosage = null,
    RequestDosageParts DosageParts = RequestDosageParts.None,
    long? ValidityEnd = null);
