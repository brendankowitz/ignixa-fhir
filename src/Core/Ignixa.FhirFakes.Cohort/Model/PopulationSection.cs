// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
using System.Text.Json.Serialization;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Who the patients are.
/// </summary>
public sealed record PopulationSection
{
    /// <summary>Birth year as a fractional calendar year (numeric); the flavor anchors births in 2062–2106.</summary>
    public DistributionSpec BirthYear { get; init; } = null!;

    /// <summary>Age in fractional years at the first admission (numeric, at least 0).</summary>
    public DistributionSpec AgeAtFirstAdmission { get; init; } = null!;

    /// <summary>FHIR administrative gender (categorical over <c>female</c>, <c>male</c>, <c>other</c>, <c>unknown</c>).</summary>
    public DistributionSpec Gender { get; init; } = null!;

    /// <summary>Share of patients recorded as deceased, in [0, 1].</summary>
    [JsonRequired]
    public double DeceasedShare { get; init; }
}
