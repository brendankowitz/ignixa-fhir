// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one lab observation. Exactly one of <see cref="Value"/> (written as
/// <c>valueQuantity</c>), <see cref="ValueString"/> and <see cref="DataAbsentReason"/> (a <c>data-absent-reason</c> coding
/// written in place of a value) must be set. <see cref="IssuedEpoch"/>, when set, is the instant the result was released,
/// written as <c>issued</c>. <see cref="Unit"/> applies to
/// <c>valueQuantity</c> and to both reference bounds. <see cref="Interpretation"/> is a
/// v3-ObservationInterpretation code (e.g. <c>H</c>, <c>L</c>, <c>N</c>). Every other nullable field
/// is omitted from the output when null. <see cref="EffectiveEpoch"/> is Unix seconds, written as a
/// US-Eastern local dateTime at <see cref="EffectivePrecision"/>; <see cref="CodeForm"/> says how the code is written.
/// <see cref="UnitCode"/> is the UCUM code of the quantities, written with the UCUM <c>system</c> after <c>unit</c>;
/// <see cref="Corrected"/> writes status <c>corrected</c> instead of <c>final</c>, and <see cref="Narrative"/> adds the
/// boilerplate narrative. <see cref="System"/> is the code's catalog entry's code system, null for the kind's standard one.
/// </summary>
internal readonly record struct LabObservationValues(
    string Id,
    string IdentifierValue,
    string Code,
    string Display,
    string PatientId,
    string? EncounterId,
    string SpecimenId,
    long EffectiveEpoch,
    DecimalLiteral? Value,
    string? ValueString,
    string? Unit,
    ScaledDecimal? ReferenceLow,
    ScaledDecimal? ReferenceHigh,
    string? Interpretation,
    string? Note,
    TimePrecision EffectivePrecision = TimePrecision.Second,
    CodeForm CodeForm = CodeForm.Standard,
    string? UnitCode = null,
    bool Corrected = false,
    bool Narrative = false,
    string? System = null,
    long? IssuedEpoch = null,
    CodedValue? DataAbsentReason = null);
