// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// A code and its display text, written as one coding of a code system the emitter fixes or, where the emitter writes a
/// catalog code, of its catalog entry's <see cref="System"/> when that is set.
/// </summary>
internal readonly record struct CodedValue(string Code, string Display, string? System = null);
