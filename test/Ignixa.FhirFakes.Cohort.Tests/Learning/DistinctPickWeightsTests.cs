// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// The pick-weight estimator on parents drawn as the engine draws them: one weighted pick after another, never repeating.
/// </summary>
public class DistinctPickWeightsTests
{
    private const int Parents = 2_000;
    private const int Samples = 20;

    public static TheoryData<string, double[], int[]> Catalogs { get; } = new()
    {
        { "a code ten times the rest together", [100, .. Enumerable.Repeat(1.0, 10)], [1, 2, 3, 4, 5] },
        { "a heavy code always among four picks", [60, 20, .. Enumerable.Repeat(1.0, 20)], [4] },
        { "a small catalog picked nearly whole", [8, 4, 2, 1], [3] },
        { "a long tail in long lists", [.. Enumerable.Range(1, 200).Select(rank => 1.0 / rank)], [5, 15, 30] },
        { "single picks", [5, 3, 2], [1] },
    };

    [Theory]
    [MemberData(nameof(Catalogs))]
    public void GivenParentsPickedWithoutRepeats_WhenEstimated_ThenTheWeightsAreUnbiased(string catalog, double[] weights, int[] picks)
    {
        // Arrange
        double total = weights.Sum();
        double[][] estimates = [.. Enumerable.Range(0, Samples).AsParallel().Select(sample => DistinctPickWeights.Estimate(weights.Length, Draw(weights, picks, sample)))];

        // Act: the mean error over the samples, whose own standard error is the spread over the root of their number.
        for (int code = 0; code < weights.Length; code++)
        {
            double truth = weights[code] / total;
            double[] errors = [.. estimates.Select(estimate => estimate[code] - truth)];
            double bias = errors.Average();
            double standardError = Math.Sqrt(errors.Sum(error => (error - bias) * (error - bias)) / (Samples - 1) / Samples);

            // Assert
            Math.Abs(bias).ShouldBeLessThan(0.003 + (4 * standardError), $"{catalog}, code {code}: {bias} beside {standardError}");
        }

        estimates.ShouldAllBe(estimate => Math.Abs(estimate.Sum() - 1) < 1e-9);
    }

    [Fact]
    public void GivenTheSameParentsInAnotherOrder_WhenEstimated_ThenTheWeightsAreIdentical()
    {
        // Arrange
        double[] weights = [100, 5, 3, 2, 1, 1];
        List<int>[] parents = [.. Draw(weights, [1, 2, 3], sample: 0)];

        // Act
        double[] forward = DistinctPickWeights.Estimate(weights.Length, parents);
        double[] backward = DistinctPickWeights.Estimate(weights.Length, Enumerable.Reverse(parents));

        // Assert
        backward.ShouldBe(forward);
    }

    [Fact]
    public void GivenParentsHoldingEveryCode_WhenEstimated_ThenTheirFrequenciesAreReturned() =>
        DistinctPickWeights.Estimate(2, [[0, 1], [1, 0]]).ShouldBe([0.5, 0.5]);

    private static IEnumerable<List<int>> Draw(double[] weights, int[] picks, int sample)
    {
        for (int parent = 0; parent < Parents; parent++)
        {
            var taken = new List<int>();
            for (int pick = 0; pick < picks[parent % picks.Length]; pick++)
            {
                double target = KeyedRandom.Uniform(new DrawKey((ulong)sample, parent, 0, 0, (ulong)pick)) * weights.Where((_, code) => !taken.Contains(code)).Sum();
                int code = Enumerable.Range(0, weights.Length).Where(code => !taken.Contains(code)).First(code => (target -= weights[code]) < 0);
                taken.Add(code);
            }

            yield return taken;
        }
    }
}
