// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
using System.Globalization;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Splits [0, 1) into consecutive sub-intervals sized by the normalized component weights, in the
/// listed order, and samples the chosen component with the draw rescaled to [0, 1) within its interval.
/// Zero-weight components own empty intervals and are never sampled.
/// </summary>
internal sealed class MixtureDistribution : IDistribution
{
    private static readonly double LargestBelowOne = Math.BitDecrement(1.0);

    private readonly IDistribution[] _components;

    // Cumulative normalized weights: component i owns [_upper[i - 1], _upper[i]). From the last positively
    // weighted component onward the bound is exactly 1, so rounding never hands a draw to a trailing zero weight.
    private readonly double[] _upper;

    // Index of the last positively weighted component: every draw, including u = 1, resolves at or before it.
    private readonly int _lastPositive;

    private MixtureDistribution(IDistribution[] components, double[] upper, int lastPositive)
    {
        _components = components;
        _upper = upper;
        _lastPositive = lastPositive;
    }

    public double Sample(double u)
    {
        int index = 0;
        while (index < _lastPositive && !(u < _upper[index]))
        {
            index++;
        }

        double lower = index == 0 ? 0.0 : _upper[index - 1];
        double width = _upper[index] - lower;
        double rescaled = width > 0 ? (u - lower) / width : 0.0;
        return _components[index].Sample(Math.Clamp(rescaled, 0.0, LargestBelowOne));
    }

    /// <summary>
    /// Validates <c>mixture</c> components at <paramref name="path"/>, adding every error found, including
    /// those of nested distributions, to <paramref name="errors"/>.
    /// </summary>
    /// <returns>The distribution, or <see langword="null"/> when errors were added.</returns>
    public static MixtureDistribution? TryCreate(IReadOnlyList<MixtureComponentSpec>? components, string path, List<ModelError> errors)
    {
        string componentsPath = $"{path}.components";
        if (components is null || components.Count == 0)
        {
            errors.Add(new ModelError(componentsPath, "A mixture distribution requires at least one component."));
            return null;
        }

        int errorCount = errors.Count;
        var distributions = new IDistribution[components.Count];
        double total = 0;
        for (int i = 0; i < components.Count; i++)
        {
            string componentPath = ModelPath.Index(componentsPath, i);
            if (components[i] is not { } component)
            {
                errors.Add(new ModelError(componentPath, "A mixture component is required."));
                continue;
            }

            if (!double.IsFinite(component.Weight) || component.Weight < 0)
            {
                errors.Add(new ModelError($"{componentPath}.weight", string.Create(CultureInfo.InvariantCulture, $"Component weights must be finite and at least 0 but is {component.Weight}.")));
            }

            total += component.Weight;
            if (component.Distribution is null)
            {
                errors.Add(new ModelError($"{componentPath}.distribution", "A mixture component requires a distribution."));
                continue;
            }

            if (DistributionFactory.TryCreate(component.Distribution, $"{componentPath}.distribution", errors) is { } distribution)
            {
                distributions[i] = distribution;
            }
        }

        if (errors.Count > errorCount)
        {
            return null;
        }

        if (!double.IsFinite(total) || total <= 0)
        {
            errors.Add(new ModelError(componentsPath, string.Create(CultureInfo.InvariantCulture, $"Component weights must sum to a finite number greater than 0 but sum to {total}.")));
            return null;
        }

        int lastPositive = 0;
        for (int i = 0; i < components.Count; i++)
        {
            if (components[i].Weight > 0)
            {
                lastPositive = i;
            }
        }

        var upper = new double[components.Count];
        double cumulative = 0;
        for (int i = 0; i < upper.Length; i++)
        {
            cumulative += components[i].Weight;
            upper[i] = i >= lastPositive ? 1.0 : cumulative / total;
        }

        return new MixtureDistribution(distributions, upper, lastPositive);
    }
}
