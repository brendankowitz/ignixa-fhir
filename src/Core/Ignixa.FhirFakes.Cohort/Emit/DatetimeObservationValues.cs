// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one datetime-valued charting observation: an event (such as a line insertion) charted at
/// <see cref="EffectiveEpoch"/> that happened at <see cref="ValueEpoch"/>. Both are Unix seconds, written as US-Eastern
/// local dateTimes; <see cref="IssuedEpoch"/>, when set, is the instant the result was made available, written as <c>issued</c>.
/// <see cref="System"/> is the code's catalog entry's code system, null for the shape's standard one.
/// </summary>
internal readonly record struct DatetimeObservationValues(
    string Id,
    string IdentifierValue,
    string Code,
    string Display,
    string PatientId,
    string EncounterId,
    long EffectiveEpoch,
    long ValueEpoch,
    string? System = null,
    long? IssuedEpoch = null);
