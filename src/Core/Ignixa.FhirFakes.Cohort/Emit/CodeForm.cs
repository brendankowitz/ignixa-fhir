// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>How a coded element is written (see <see cref="CodeableConceptTemplate"/>).</summary>
internal enum CodeForm
{
    /// <summary>One coding in the element's standard code system.</summary>
    Standard = 0,

    /// <summary>One coding with the same code and display in the run's local code system.</summary>
    LocalSystem = 1,

    /// <summary>No coding: the display alone, as the element's <c>text</c>.</summary>
    TextOnly = 2,
}
