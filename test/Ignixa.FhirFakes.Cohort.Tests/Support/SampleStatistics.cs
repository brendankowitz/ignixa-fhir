// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>
/// Rank correlation and the two-sample Kolmogorov-Smirnov distance, for checking the statistical shape of generated values.
/// Rank-based so the measures are invariant under each item's monotone marginal; ties get their average rank.
/// </summary>
internal static class SampleStatistics
{
    /// <summary>Spearman's rank correlation of paired samples.</summary>
    public static double Spearman(IReadOnlyList<(double X, double Y)> pairs) =>
        Pearson(Ranks([.. pairs.Select(p => p.X)]), Ranks([.. pairs.Select(p => p.Y)]));

    /// <summary>The largest absolute difference between the empirical CDFs of two samples.</summary>
    public static double KolmogorovSmirnov(IReadOnlyList<double> first, IReadOnlyList<double> second)
    {
        double[] a = [.. first.Order()];
        double[] b = [.. second.Order()];
        int i = 0;
        int j = 0;
        double distance = 0;
        while (i < a.Length && j < b.Length)
        {
            double x = Math.Min(a[i], b[j]);
            while (i < a.Length && a[i] <= x)
            {
                i++;
            }

            while (j < b.Length && b[j] <= x)
            {
                j++;
            }

            distance = Math.Max(distance, Math.Abs(((double)i / a.Length) - ((double)j / b.Length)));
        }

        return distance;
    }

    private static double Pearson(double[] x, double[] y)
    {
        double meanX = x.Average();
        double meanY = y.Average();
        double covariance = 0;
        double varianceX = 0;
        double varianceY = 0;
        for (int k = 0; k < x.Length; k++)
        {
            covariance += (x[k] - meanX) * (y[k] - meanY);
            varianceX += (x[k] - meanX) * (x[k] - meanX);
            varianceY += (y[k] - meanY) * (y[k] - meanY);
        }

        return covariance / Math.Sqrt(varianceX * varianceY);
    }

    private static double[] Ranks(double[] values)
    {
        int[] order = [.. Enumerable.Range(0, values.Length).OrderBy(k => values[k])];
        var ranks = new double[values.Length];
        for (int start = 0; start < order.Length;)
        {
            int end = start;
            while (end + 1 < order.Length && values[order[end + 1]] == values[order[start]])
            {
                end++;
            }

            double rank = (start + end) / 2.0;
            for (int k = start; k <= end; k++)
            {
                ranks[order[k]] = rank;
            }

            start = end + 1;
        }

        return ranks;
    }
}
