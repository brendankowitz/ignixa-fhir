// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one completed medication administration of <see cref="Medication"/>, coded inline. Times are
/// Unix seconds, written as US-Eastern local dateTimes at <see cref="EffectivePrecision"/>: <see cref="EffectiveStart"/>
/// alone is written as <c>effectiveDateTime</c>; with <see cref="EffectiveEnd"/> (not before the start) the two are
/// written as <c>effectivePeriod</c>. <see cref="RequestId"/> is the MedicationRequest it carries out, or
/// <see langword="null"/> for a standalone administration. <see cref="Dosage"/>, when set, is written as its dosage, an ICU's
/// with <see cref="DoseGiven"/>, when set, in place of its dose.
/// </summary>
internal readonly record struct MedicationAdministrationValues(
    string Id,
    string IdentifierValue,
    MedicationConcept Medication,
    string PatientId,
    string EncounterId,
    long EffectiveStart,
    long? EffectiveEnd,
    string? RequestId,
    TimePrecision EffectivePrecision = TimePrecision.Second,
    DosageTemplate? Dosage = null,
    ScaledDecimal? DoseGiven = null);
