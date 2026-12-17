// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// A distribution as written in a cohort model. Only the fields of its family are read:
/// <c>const</c> uses <see cref="Value"/>; <c>quantiles</c> uses <see cref="Knots"/> (values at equally
/// spaced probabilities 0..1, non-decreasing); <c>mixture</c> uses <see cref="Components"/>, in the
/// listed order; <c>categorical</c> uses <see cref="Weights"/>, whose key order is irrelevant. Collections
/// are frozen on construction: lists are copied and <see cref="Weights"/> is ordinal-sorted by key.
/// </summary>
/// <param name="Family">One of <c>const</c>, <c>quantiles</c>, <c>mixture</c> or <c>categorical</c>.</param>
/// <param name="Value">The constant of a <c>const</c> distribution.</param>
/// <param name="Knots">The quantile knots of a <c>quantiles</c> distribution; at least two.</param>
/// <param name="Weights">The non-negative key weights of a <c>categorical</c> distribution; their sum must be positive.</param>
/// <param name="Components">The components of a <c>mixture</c> distribution; at least one has positive weight.</param>
public sealed record DistributionSpec(
    string Family,
    double? Value,
    IReadOnlyList<double>? Knots,
    IReadOnlyDictionary<string, double>? Weights,
    IReadOnlyList<MixtureComponentSpec>? Components)
{
    private readonly IReadOnlyList<double>? _knots = ModelCollections.ListOrNull(Knots);
    private readonly IReadOnlyDictionary<string, double>? _weights = ModelCollections.SortedMapOrNull(Weights);
    private readonly IReadOnlyList<MixtureComponentSpec>? _components = ModelCollections.ListOrNull(Components);

    /// <summary>The quantile knots of a <c>quantiles</c> distribution; at least two.</summary>
    public IReadOnlyList<double>? Knots { get => _knots; init => _knots = ModelCollections.ListOrNull(value); }

    /// <summary>The non-negative key weights of a <c>categorical</c> distribution, ordinal-sorted by key.</summary>
    public IReadOnlyDictionary<string, double>? Weights { get => _weights; init => _weights = ModelCollections.SortedMapOrNull(value); }

    /// <summary>The components of a <c>mixture</c> distribution, in the listed order.</summary>
    public IReadOnlyList<MixtureComponentSpec>? Components { get => _components; init => _components = ModelCollections.ListOrNull(value); }
}
