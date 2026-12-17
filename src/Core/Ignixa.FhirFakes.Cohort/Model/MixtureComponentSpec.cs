// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Serialization;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// One component of a <c>mixture</c> distribution.
/// </summary>
/// <param name="Weight">Relative weight; finite and at least zero, and at least one component of a mixture is
/// positive. Weights need not sum to one; zero-weight components are never sampled. Required: a component without a
/// weight is rejected rather than read as zero.</param>
/// <param name="Distribution">The numeric distribution sampled when this component is chosen.</param>
public sealed record MixtureComponentSpec([property: JsonRequired] double Weight, DistributionSpec Distribution);
