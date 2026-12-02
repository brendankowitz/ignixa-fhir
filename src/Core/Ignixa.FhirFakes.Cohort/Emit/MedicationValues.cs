// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>One catalog Medication: a drug's <see cref="Code"/> in <see cref="System"/>, null for RxNorm.</summary>
internal readonly record struct MedicationValues(
    string Id,
    string IdentifierValue,
    string Code,
    string? System = null);
