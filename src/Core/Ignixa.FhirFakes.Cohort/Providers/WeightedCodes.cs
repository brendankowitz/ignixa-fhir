// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// An authored, closed vocabulary a provider draws from: codes of one code system with their displays and weights,
/// picked by a uniform draw like a model's categorical distribution (weights laid out over [0, 1) in ordinal code order).
/// Immutable after construction, so thread-safe.
/// </summary>
internal sealed class WeightedCodes
{
    private readonly ICategoricalDistribution _distribution;
    private readonly Dictionary<string, CodedValue> _codings;

    /// <param name="name">Names the vocabulary in the error of an invalid weight table.</param>
    /// <param name="entries">The codes, their displays and their non-negative weights, which must sum to a positive value.</param>
    public WeightedCodes(string name, IReadOnlyList<(string Code, string Display, double Weight)> entries)
    {
        _distribution = DistributionFactory.CreateCategorical(
            new DistributionSpec(
                DistributionFactory.CategoricalFamily,
                Value: null,
                Knots: null,
                Weights: entries.ToDictionary(entry => entry.Code, entry => entry.Weight, StringComparer.Ordinal),
                Components: null),
            name);
        _codings = entries.ToDictionary(entry => entry.Code, entry => new CodedValue(entry.Code, entry.Display), StringComparer.Ordinal);
    }

    /// <summary>The coding <paramref name="u"/> (uniform on [0, 1)) picks.</summary>
    public CodedValue Pick(double u) => _codings[_distribution.Pick(u)];

    /// <summary>
    /// A coding with probability <paramref name="share"/>, else null. One draw both decides and picks: below the share,
    /// <c>u / share</c> is itself uniform on [0, 1).
    /// </summary>
    public CodedValue? PickPresent(double u, double share) => u < share ? Pick(u / share) : null;
}
