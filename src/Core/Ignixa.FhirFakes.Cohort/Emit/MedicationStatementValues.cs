// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one active medication statement: an RxNorm-coded medicine the patient reports taking,
/// recorded during an encounter. <see cref="DateAsserted"/> is Unix seconds, written as a US-Eastern local dateTime at
/// <see cref="DateAssertedPrecision"/>. <see cref="System"/> is the code's catalog entry's code system, null for the kind's standard one.
/// </summary>
internal readonly record struct MedicationStatementValues(
    string Id,
    string IdentifierValue,
    string Code,
    string Display,
    string PatientId,
    string EncounterId,
    long DateAsserted,
    CodeForm CodeForm = CodeForm.Standard,
    TimePrecision DateAssertedPrecision = TimePrecision.Second,
    string? System = null);
