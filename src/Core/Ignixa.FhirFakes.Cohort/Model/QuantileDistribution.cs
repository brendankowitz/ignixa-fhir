// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
using System.Globalization;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// A piecewise-linear inverse CDF: knot i is the value at probability i / (n - 1).
/// </summary>
internal sealed class QuantileDistribution : IDistribution
{
    private readonly double[] _knots;

    private QuantileDistribution(double[] knots) => _knots = knots;

    public double Sample(double u)
    {
        int last = _knots.Length - 1;
        double position = u * last;
        if (!(position < last))
        {
            return _knots[last];
        }

        if (position <= 0)
        {
            return _knots[0];
        }

        int index = (int)position;
        double low = _knots[index];
        double high = _knots[index + 1];

        // Rounding of (high - low) * fraction can overshoot by an ulp; clamping keeps samples monotone in u.
        return Math.Min(low + ((high - low) * (position - index)), high);
    }

    /// <summary>
    /// Validates <c>quantiles</c> knots at <paramref name="path"/>, adding every error found to <paramref name="errors"/>.
    /// </summary>
    /// <returns>The distribution, or <see langword="null"/> when errors were added.</returns>
    public static QuantileDistribution? TryCreate(IReadOnlyList<double>? knots, string path, List<ModelError> errors)
    {
        string knotsPath = $"{path}.knots";
        if (knots is null || knots.Count < 2)
        {
            errors.Add(new ModelError(knotsPath, string.Create(CultureInfo.InvariantCulture, $"A quantiles distribution requires at least 2 knots but has {knots?.Count ?? 0}.")));
            return null;
        }

        int errorCount = errors.Count;
        double previous = double.NegativeInfinity;
        for (int i = 0; i < knots.Count; i++)
        {
            double knot = knots[i];
            if (!double.IsFinite(knot))
            {
                errors.Add(new ModelError(ModelPath.Index(knotsPath, i), "Knots must be finite numbers."));
                continue;
            }

            if (knot < previous)
            {
                errors.Add(new ModelError(ModelPath.Index(knotsPath, i), string.Create(CultureInfo.InvariantCulture, $"Knots must be non-decreasing but {knot} follows {previous}.")));
            }

            previous = knot;
        }

        if (errors.Count > errorCount)
        {
            return null;
        }

        if (!double.IsFinite(knots[^1] - knots[0]))
        {
            errors.Add(new ModelError(knotsPath, "The knot range (last minus first) must be a finite number."));
            return null;
        }

        return new QuantileDistribution([.. knots]);
    }
}
