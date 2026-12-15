// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
using System.Globalization;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Splits [0, 1) into consecutive sub-intervals sized by the normalized component weights, in the
/// listed order, and samples the chosen component with the draw rescaled to [0, 1) within its interval.
/// Zero-weight components own empty intervals and are never sampled.
/// </summary>
internal sealed class MixtureDistribution : IDistribution
{
    private static readonly double LargestBelowOne = Math.BitDecrement(1.0);

    // The components laid over [0, 1) by normalized weight; a trailing zero-weight component owns no draw.
    private readonly WeightedChoice<IDistribution> _components;

    private MixtureDistribution(WeightedChoice<IDistribution> components)
    {
        _components = components;
    }

    public double Sample(double u)
    {
        int index = _components.PickIndex(u, out double lower, out double upper);
        double width = upper - lower;

        // Normalization can collapse a tiny positive weight's interval to zero width; only u = 1 reaches such an entry (as the
        // last positively weighted one), and it keeps u = 1 at the component's upper end rather than its lower.
        double rescaled = width > 0 ? (u - lower) / width : (u >= upper ? 1.0 : 0.0);
        return _components.Values[index].Sample(Math.Clamp(rescaled, 0.0, LargestBelowOne));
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

        var entries = new (IDistribution Value, double Weight)[components.Count];
        for (int i = 0; i < entries.Length; i++)
        {
            entries[i] = (distributions[i], components[i].Weight);
        }

        return new MixtureDistribution(new WeightedChoice<IDistribution>(entries));
    }
}
