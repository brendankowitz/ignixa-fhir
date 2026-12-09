// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Terminology;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// A medication coded inline as a <c>medicationCodeableConcept</c>: <see cref="Code"/> in <see cref="System"/> (null for
/// <see cref="RxNorm"/>), with <see cref="Display"/> as its display or text where the kind writes one. A medication
/// without a code (a compound the model gives none) is written as its display alone, as <c>text</c>.
/// </summary>
internal readonly record struct MedicationConcept(string? Code, string Display, string? System)
{
    /// <summary>The standard system of formulary codes.</summary>
    public const string RxNorm = CodeSystems.RxNorm;
}
