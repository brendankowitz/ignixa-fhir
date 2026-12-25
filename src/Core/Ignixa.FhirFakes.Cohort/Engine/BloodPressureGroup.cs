// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Cohort.Providers;

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// The blood pressures one round charts (LOINC diastolic 8462-4, mean 8478-0 and systolic 8480-6, in mmHg). One reading gives
/// all of them, so under every <see cref="FidelityTier"/> their normal scores are correlated and their values ordered:
/// diastolic below mean below systolic, with a pulse pressure of at least <see cref="MinPulsePressure"/>. Immutable, so
/// thread-safe.
/// </summary>
/// <remarks>
/// The correlations are authored: strong between diastolic and systolic, and between each and the mean what a mean of the
/// diastolic plus a third of the pulse pressure gives, less a little noise. Correlating keeps every marginal; ordering
/// raises a value only in the rare round that needs it (under 2% on the default model), which leaves the marginals within
/// verification's tolerance.
/// </remarks>
internal sealed class BloodPressureGroup
{
    /// <summary>The least systolic minus diastolic pressure, in mmHg.</summary>
    internal const double MinPulsePressure = 20;

    // The least distance of the mean from the diastolic and from the systolic, in mmHg.
    private const double MinMeanGap = 5;

    private const int Diastolic = 0;
    private const int Mean = 1;
    private const int Systolic = 2;

    private static readonly string[] Codes = ["8462-4", "8478-0", "8480-6"];

    private static readonly double[][] Correlations =
    [
        [1, 0.96, 0.85],
        [0.96, 1, 0.94],
        [0.85, 0.94, 1],
    ];

    // Each pressure's position in the group, or -1 when the group does not chart it.
    private readonly int[] _positionOf;
    private readonly int[] _positions;
    private readonly CorrelationFactor _factor;

    private BloodPressureGroup(int[] positionOf)
    {
        int[] charted = [.. Enumerable.Range(0, Codes.Length).Where(pressure => positionOf[pressure] >= 0)];
        _positionOf = positionOf;
        _positions = [.. charted.Select(pressure => positionOf[pressure])];
        _factor = CorrelationFactor.Create([.. charted.Select(row => charted.Select(column => Correlations[row][column]).ToArray())], charted.Length, "$.items");
    }

    /// <summary>The positions in the group of the pressures it charts: two or three.</summary>
    public ReadOnlySpan<int> Positions => _positions;

    /// <summary>The blood pressures among <paramref name="items"/>, or null when fewer than two of them are.</summary>
    public static BloodPressureGroup? Of(IReadOnlyList<MeasuredItem> items)
    {
        int[] positionOf = [-1, -1, -1];
        for (int position = 0; position < items.Count; position++)
        {
            int pressure = Array.IndexOf(Codes, items[position].Code);
            if (pressure >= 0 && items[position] is { System: null, Unit: "mm[Hg]" or "mmHg" })
            {
                positionOf[pressure] = position;
            }
        }

        return positionOf.Count(position => position >= 0) < 2 ? null : new BloodPressureGroup(positionOf);
    }

    /// <summary>Correlates the pressures' scores among the group's independent standard normal <paramref name="scores"/>, in place.</summary>
    public void Mix(Span<double> scores)
    {
        Span<double> pressures = stackalloc double[Codes.Length];
        pressures = pressures[.._positions.Length];
        for (int i = 0; i < _positions.Length; i++)
        {
            pressures[i] = scores[_positions[i]];
        }

        _factor.Mix(pressures);
        for (int i = 0; i < _positions.Length; i++)
        {
            scores[_positions[i]] = pressures[i];
        }
    }

    /// <summary>Orders the pressures among the group's <paramref name="values"/> in place, raising the upper of two that are too close.</summary>
    public void Order(Span<ScaledDecimal> values)
    {
        Raise(values, Mean, Diastolic, MinMeanGap);
        Raise(values, Systolic, Diastolic, MinPulsePressure);
        Raise(values, Systolic, Mean, MinMeanGap);
    }

    private void Raise(Span<ScaledDecimal> values, int upper, int lower, double gap)
    {
        if (_positionOf[upper] < 0 || _positionOf[lower] < 0)
        {
            return;
        }

        ref ScaledDecimal value = ref values[_positionOf[upper]];
        double least = values[_positionOf[lower]].ToDouble() + gap;
        if (value.ToDouble() < least)
        {
            value = ScaledDecimal.Round(least, value.Scale);
        }
    }
}
