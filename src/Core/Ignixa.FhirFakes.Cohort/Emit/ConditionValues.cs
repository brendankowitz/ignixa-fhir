// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one encounter diagnosis. Every string field is required; <see cref="CodeForm"/> defaults to the
/// standard coding, and <see cref="RecordedEpoch"/> (an overlay episode's anchor) to no <c>recordedDate</c>.
/// <see cref="System"/> is the code's catalog entry's code system, null for the kind's standard one.
/// </summary>
internal readonly record struct ConditionValues(
    string Id,
    string IdentifierValue,
    string Code,
    string Display,
    string PatientId,
    string EncounterId,
    CodeForm CodeForm = CodeForm.Standard,
    long? RecordedEpoch = null,
    string? System = null);
