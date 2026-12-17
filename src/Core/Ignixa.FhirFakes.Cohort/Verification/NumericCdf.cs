// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Verification;

/// <summary>
/// The cumulative distribution function of a numeric model distribution (<c>const</c>, <c>quantiles</c>, <c>mixture</c>),
/// with the transforms the engine applies before a value is written, and the Kolmogorov-Smirnov distance between two
/// such functions. Immutable.
/// </summary>
/// <remarks>
/// A <c>quantiles</c> table is a piecewise-linear inverse CDF, so its CDF is piecewise linear between its knots and jumps
/// where knots repeat; a <c>const</c> is a unit step; a <c>mixture</c> the weighted sum of its components.
/// <see cref="Breakpoints"/> holds every value where the function bends or jumps, which is what makes
/// <see cref="KolmogorovSmirnov"/> exact for piecewise-linear functions rather than an approximation on an arbitrary grid.
/// </remarks>
internal sealed class NumericCdf
{
    // Points evaluated inside each interval between breakpoints, for the functions that are not linear there.
    private const int InteriorPoints = 3;

    private readonly Func<double, double> _at;
    private readonly Func<double, double> _below;

    private NumericCdf(Func<double, double> at, Func<double, double> below, IEnumerable<double> breakpoints)
    {
        _at = at;
        _below = below;
        Breakpoints = [.. breakpoints.Distinct().Order()];
    }

    /// <summary>Every value where the function is not linear, ascending and distinct.</summary>
    public IReadOnlyList<double> Breakpoints { get; }

    /// <summary>Builds the CDF of a numeric distribution of a validated model.</summary>
    /// <exception cref="ArgumentException">The family is not numeric, or the spec lacks its family's field.</exception>
    public static NumericCdf Of(DistributionSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Family switch
        {
            DistributionFactory.ConstFamily when spec.Value is { } value => Step(value),
            DistributionFactory.QuantilesFamily when spec.Knots is { Count: >= 2 } knots => Table([.. knots]),
            DistributionFactory.MixtureFamily when spec.Components is { Count: > 0 } components => Mixture(components),
            _ => throw new ArgumentException($"A '{spec.Family}' distribution without its values has no numeric CDF.", nameof(spec)),
        };
    }

    /// <summary>
    /// Returns the largest distance between <paramref name="expected"/> and <paramref name="observed"/> beyond what
    /// rounding by up to <paramref name="tolerance"/> explains: <c>sup max(E(x - t) - O(x), O(x) - E(x + t), 0)</c>. A value
    /// rounded to the nearest multiple of <c>2t</c> lies within <c>t</c> of the value drawn, so its CDF lies between
    /// <c>E(x - t)</c> and <c>E(x + t)</c>; with <paramref name="tolerance"/> 0 this is the plain KS distance.
    /// </summary>
    public static double KolmogorovSmirnov(NumericCdf expected, NumericCdf observed, double tolerance)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(observed);
        ArgumentOutOfRangeException.ThrowIfNegative(tolerance);
        double[] grid =
        [
            .. observed.Breakpoints
                .Concat(expected.Breakpoints.Select(point => point - tolerance))
                .Concat(expected.Breakpoints.Select(point => point + tolerance))
                .Distinct()
                .Order(),
        ];

        double distance = 0;
        for (int i = 0; i < grid.Length; i++)
        {
            distance = Math.Max(distance, DistanceAt(grid[i]));
            if (i + 1 < grid.Length)
            {
                double width = grid[i + 1] - grid[i];
                for (int k = 1; k <= InteriorPoints; k++)
                {
                    distance = Math.Max(distance, DistanceAt(grid[i] + (width * k / (InteriorPoints + 1))));
                }
            }
        }

        return distance;

        // Between grid points every linear function is linear, so its supremum there is a one-sided limit at an end:
        // right limits (At) for the interval after x, left limits (Below) for the interval before it.
        double DistanceAt(double x) => Math.Max(
            Math.Max(expected.At(x - tolerance) - observed.At(x), observed.At(x) - expected.At(x + tolerance)),
            Math.Max(expected.Below(x - tolerance) - observed.Below(x), observed.Below(x) - expected.Below(x + tolerance)));
    }

    /// <summary>P(X ≤ <paramref name="x"/>).</summary>
    public double At(double x) => _at(x);

    /// <summary>P(X &lt; <paramref name="x"/>).</summary>
    public double Below(double x) => _below(x);

    /// <summary>The CDF of <c>factor · X</c>, for a density dial (<paramref name="factor"/> at least 0).</summary>
    public NumericCdf Scaled(double factor)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(factor);
        return factor == 0
            ? Step(0)
            : new NumericCdf(x => _at(x / factor), x => _below(x / factor), Breakpoints.Select(point => point * factor));
    }

    /// <summary>The CDF of <c>min(X, cap)</c>.</summary>
    public NumericCdf CappedAt(double cap) => new(
        x => x >= cap ? 1 : _at(x),
        x => x > cap ? 1 : _below(x),
        Breakpoints.Where(point => point < cap).Append(cap));

    /// <summary>The CDF of <c>min(X, Y)</c> for <c>Y</c> independent of <c>X</c> with CDF <paramref name="other"/>.</summary>
    public NumericCdf MinimumWith(NumericCdf other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new NumericCdf(
            x => 1 - ((1 - _at(x)) * (1 - other._at(x))),
            x => 1 - ((1 - _below(x)) * (1 - other._below(x))),
            Breakpoints.Concat(other.Breakpoints));
    }

    private static NumericCdf Step(double value) => new(x => x >= value ? 1 : 0, x => x > value ? 1 : 0, [value]);

    // Knot i is the value at probability i / (n - 1), linear between knots: a repeated knot is a jump.
    private static NumericCdf Table(double[] knots)
    {
        int last = knots.Length - 1;
        return new NumericCdf(At, Below, knots);

        double At(double x)
        {
            if (x < knots[0])
            {
                return 0;
            }

            if (x >= knots[last])
            {
                return 1;
            }

            // The last knot at or below x; x < knots[last], so i < last and knots[i + 1] > x >= knots[i].
            int i = UpperBound(knots, x) - 1;
            return (i + ((x - knots[i]) / (knots[i + 1] - knots[i]))) / last;
        }

        double Below(double x)
        {
            if (x <= knots[0])
            {
                return 0;
            }

            if (x > knots[last])
            {
                return 1;
            }

            // The first knot at or above x; x > knots[0], so j > 0 and knots[j - 1] < x <= knots[j].
            int j = LowerBound(knots, x);
            return (j - 1 + ((x - knots[j - 1]) / (knots[j] - knots[j - 1]))) / last;
        }
    }

    private static NumericCdf Mixture(IReadOnlyList<MixtureComponentSpec> components)
    {
        double total = components.Sum(component => component.Weight);
        (double Share, NumericCdf Cdf)[] parts =
        [
            .. components.Where(component => component.Weight > 0).Select(component => (component.Weight / total, Of(component.Distribution))),
        ];
        return new NumericCdf(
            x => parts.Sum(part => part.Share * part.Cdf.At(x)),
            x => parts.Sum(part => part.Share * part.Cdf.Below(x)),
            parts.SelectMany(part => part.Cdf.Breakpoints));
    }

    // The index of the first element greater than value.
    private static int UpperBound(double[] sorted, double value)
    {
        int low = 0;
        int high = sorted.Length;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (sorted[middle] <= value)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    // The index of the first element at or above value.
    private static int LowerBound(double[] sorted, double value)
    {
        int low = 0;
        int high = sorted.Length;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (sorted[middle] < value)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }
}
