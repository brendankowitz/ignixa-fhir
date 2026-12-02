// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// A minimum inhibitory concentration in µg/mL (UCUM <c>ug/mL</c>), written as a susceptibility's <c>valueQuantity</c>:
/// <see cref="Value"/>, with the FHIR quantity <see cref="Comparator"/> (<c>&lt;=</c> or <c>&gt;=</c>) when the result lies at
/// the end of the dilutions tested, or null for an exact one.
/// </summary>
internal readonly record struct MicQuantity(string? Comparator, ScaledDecimal Value);
