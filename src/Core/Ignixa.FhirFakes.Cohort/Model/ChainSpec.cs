// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
using System.Text.Json.Serialization;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// One parent→children resource chain, keyed by its name: <c>requestToDispense</c>, <c>requestToAdministration</c>,
/// <c>testToOrganism</c> or <c>organismToSusceptibility</c>.
/// </summary>
public sealed record ChainSpec
{
    /// <summary>Share of parents with at least one child, in [0, 1].</summary>
    [JsonRequired]
    public double Share { get; init; }

    /// <summary>
    /// Children of a parent that has any (numeric, at least 1; rounded to the nearest count). For
    /// <c>requestToAdministration</c> they are the doses planned; those due after the discharge are not given.
    /// </summary>
    public DistributionSpec Children { get; init; } = null!;
}
