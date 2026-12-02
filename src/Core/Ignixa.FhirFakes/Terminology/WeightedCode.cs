// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
using Ignixa.FhirFakes.Scenarios.Codes;

namespace Ignixa.FhirFakes.Terminology;

/// <summary>
/// A code and its relative weight in a table drawn with <see cref="Determinism.WeightedChoice{T}"/>. Weights need not sum
/// to 1; a table is normalized when it is drawn.
/// </summary>
/// <param name="Code">The coded value.</param>
/// <param name="Weight">The non-negative relative weight.</param>
public sealed record WeightedCode(FhirCode Code, double Weight);
