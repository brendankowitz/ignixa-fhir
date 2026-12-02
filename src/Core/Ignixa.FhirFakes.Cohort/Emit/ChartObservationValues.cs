// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one chart observation. <see cref="EffectiveEpoch"/> and <see cref="IssuedEpoch"/> are Unix seconds,
/// written as US-Eastern local times; a null <see cref="IssuedEpoch"/> leaves out <c>issued</c>. Exactly one of
/// <see cref="Value"/> (a <c>valueQuantity</c>), <see cref="ValueString"/> and <see cref="DataAbsentReason"/> (a
/// <c>data-absent-reason</c> coding written in place of a value) is set. A null <see cref="Unit"/> leaves the quantities
/// without their unit text, a null <see cref="UnitCode"/> without the UCUM <c>system</c> and <c>code</c>; both apply to the
/// value and to the reference bounds, either of which may be null. <see cref="Corrected"/> writes status <c>corrected</c>
/// instead of <c>final</c>. <see cref="System"/> is the code's catalog entry's code system, null for the shape's standard one.
/// </summary>
internal readonly record struct ChartObservationValues(
    string Id,
    string IdentifierValue,
    string Code,
    string Display,
    string PatientId,
    string EncounterId,
    long EffectiveEpoch,
    DecimalLiteral? Value,
    string? Unit,
    string? UnitCode = null,
    bool Corrected = false,
    string? System = null,
    long? IssuedEpoch = null,
    string? ValueString = null,
    CodedValue? DataAbsentReason = null,
    ScaledDecimal? ReferenceLow = null,
    ScaledDecimal? ReferenceHigh = null);
