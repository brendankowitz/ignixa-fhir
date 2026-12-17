// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

public class DistributionTests
{
    private const string SpecPath = "$.x";

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.25, 5.0)]
    [InlineData(0.5, 10.0)]
    [InlineData(0.75, 15.0)]
    public void GivenKnots_WhenSampled_ThenLinear(double u, double e) => Q([0, 10, 20]).Sample(u).ShouldBe(e);

    [Fact]
    public void GivenFlatKnots_WhenSampled_ThenConstant() => Q([1, 1, 1]).Sample(0.37).ShouldBe(1.0);

    [Fact]
    public void GivenFlatSegment_WhenSampled_ThenNoNaN() => double.IsNaN(Q([0, 5, 5, 9]).Sample(0.5)).ShouldBeFalse();

    [Fact]
    public void GivenUnitDraw_WhenSampled_ThenLastKnot() => Q([0, 10, 20]).Sample(1.0).ShouldBe(20.0);

    [Fact]
    public void GivenDrawJustBelowOne_WhenSampled_ThenWithinLastSegment() =>
        Q([0, 10, 20]).Sample(Math.BitDecrement(1.0)).ShouldBeInRange(10.0, 20.0);

    [Fact]
    public void GivenSentinelMixture_WhenSampled_ThenSpikeShare() => SpikeShare(0.98, 0.02, 999999, draws: 100_000).ShouldBe(0.02, 0.002);

    [Fact]
    public void GivenMixture_WhenSampled_ThenComponentReceivesRescaledDraw()
    {
        // Arrange
        IDistribution mixture = DistributionFactory.Create(
            Mixture(new MixtureComponentSpec(1, Quantiles(0, 10)), new MixtureComponentSpec(3, Quantiles(100, 200))),
            SpecPath);

        // Act
        double[] samples = [mixture.Sample(0.0), mixture.Sample(0.125), mixture.Sample(0.25), mixture.Sample(0.625)];

        // Assert
        samples.ShouldBe([0.0, 5.0, 100.0, 150.0]);
    }

    [Fact]
    public void GivenMixture_WhenSampledAtUnitDraw_ThenLastComponentUpperBound()
    {
        // Arrange
        IDistribution mixture = DistributionFactory.Create(
            Mixture(new MixtureComponentSpec(0.1, Quantiles(0, 10)), new MixtureComponentSpec(0.2, Quantiles(100, 200))),
            SpecPath);

        // Act
        double sample = mixture.Sample(1.0);

        // Assert
        sample.ShouldBeInRange(100.0, 200.0);
    }

    [Fact]
    public void GivenTinyLastWeightWhoseIntervalCollapses_WhenSampledAtUnitDraw_ThenComponentLowerEndUntilAnEngineBump()
    {
        // Arrange: 1e-20 is below half an ulp of 1, so the second component owns the zero-width interval [1, 1].
        IDistribution mixture = DistributionFactory.Create(
            Mixture(new MixtureComponentSpec(1, Quantiles(0, 10)), new MixtureComponentSpec(1e-20, Quantiles(100, 200))),
            SpecPath);

        // Act
        double atOne = mixture.Sample(1.0);
        double belowOne = mixture.Sample(Math.BitDecrement(1.0));

        // Assert
        atOne.ShouldBe(100.0);
        belowOne.ShouldBe(10.0, 1e-9);
    }

    [Fact]
    public void GivenConst_WhenSampled_ThenValue() =>
        DistributionFactory.Create(new DistributionSpec("const", 4.5, null, null, null), SpecPath).Sample(0.9).ShouldBe(4.5);

    [Fact]
    public void GivenWeightsInAnyKeyOrder_WhenPicked_ThenSameResults() => Picks(["b:3", "a:1"]).ShouldBe(Picks(["a:1", "b:3"]));

    [Fact]
    public void GivenCategorical_WhenCreated_ThenKeysOrdinalSorted() =>
        Categorical(["b:1", "a:1", "B:1", "aa:1"]).Keys.ShouldBe(["B", "a", "aa", "b"]);

    [Fact]
    public void GivenCategorical_WhenPickedManyTimes_ThenFrequenciesMatchWeights()
    {
        // Arrange
        ICategoricalDistribution categorical = Categorical(["red:5", "green:3", "blue:2", "none:0"]);

        // Act
        Dictionary<string, int> counts = new(StringComparer.Ordinal);
        for (int i = 0; i < 100_000; i++)
        {
            string key = categorical.Pick(Draw(i));
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        // Assert
        (counts.GetValueOrDefault("red") / 100_000.0).ShouldBe(0.5, 0.01);
        (counts.GetValueOrDefault("green") / 100_000.0).ShouldBe(0.3, 0.01);
        (counts.GetValueOrDefault("blue") / 100_000.0).ShouldBe(0.2, 0.01);
        counts.ContainsKey("none").ShouldBeFalse();
    }

    [Fact]
    public void GivenTrailingZeroWeight_WhenPickedNearOne_ThenNeverPicksZeroWeightKey() =>
        Categorical(["a:1", "z:0"]).Pick(Math.BitDecrement(1.0)).ShouldBe("a");

    [Fact]
    public void GivenUnknownFamily_WhenCreated_ThenErrorAtPath() =>
        Should.Throw<ModelValidationException>(() => DistributionFactory.Create(new("weibull", null, null, null, null), "$.x")).Errors[0].JsonPath.ShouldBe("$.x");

    [Theory]
    [InlineData(new double[0])]
    [InlineData(new double[] { 3 })]
    public void GivenFewerThanTwoKnots_WhenCreated_ThenErrorAtKnots(double[] knots) =>
        Errors(() => Q(knots)).ShouldBe([SpecPath + ".knots"]);

    [Fact]
    public void GivenMissingKnots_WhenCreated_ThenErrorAtKnots() =>
        Errors(() => DistributionFactory.Create(new DistributionSpec("quantiles", null, null, null, null), SpecPath)).ShouldBe([SpecPath + ".knots"]);

    [Fact]
    public void GivenDecreasingAndNonFiniteKnots_WhenCreated_ThenEveryErrorReported() =>
        Errors(() => Q([0, 5, 4, double.NaN, double.PositiveInfinity])).ShouldBe([SpecPath + ".knots[2]", SpecPath + ".knots[3]", SpecPath + ".knots[4]"]);

    [Fact]
    public void GivenKnotRangeOverflowing_WhenCreated_ThenErrorAtKnots() =>
        Errors(() => Q([-double.MaxValue, double.MaxValue])).ShouldBe([SpecPath + ".knots"]);

    [Fact]
    public void GivenConstWithoutValue_WhenCreated_ThenErrorAtValue() =>
        Errors(() => DistributionFactory.Create(new DistributionSpec("const", null, null, null, null), SpecPath)).ShouldBe([SpecPath + ".value"]);

    [Fact]
    public void GivenNegativeWeight_WhenCreatedCategorical_ThenErrorAtWeight() =>
        Errors(() => Categorical(["a:1", "b:-1"])).ShouldBe([SpecPath + ".weights.b"]);

    [Fact]
    public void GivenWeightKeyNeedingQuotes_WhenInvalid_ThenBracketedPath() =>
        Errors(() => Categorical(["a b:-1", "c:1"])).ShouldBe([SpecPath + ".weights['a b']"]);

    [Fact]
    public void GivenWeightsSummingToZero_WhenCreatedCategorical_ThenErrorAtWeights() =>
        Errors(() => Categorical(["a:0", "b:0"])).ShouldBe([SpecPath + ".weights"]);

    [Fact]
    public void GivenNumericFamily_WhenCreatedCategorical_ThenErrorAtPath() =>
        Errors(() => DistributionFactory.CreateCategorical(Quantiles(0, 1), SpecPath)).ShouldBe([SpecPath]);

    [Fact]
    public void GivenCategoricalFamily_WhenCreatedNumeric_ThenErrorAtPath() =>
        Errors(() => DistributionFactory.Create(CategoricalSpec(["a:1"]), SpecPath)).ShouldBe([SpecPath]);

    [Fact]
    public void GivenInvalidMixtureComponents_WhenCreated_ThenNestedPathsForEveryError()
    {
        // Arrange
        DistributionSpec spec = Mixture(
            new MixtureComponentSpec(-1, Quantiles(0, 1)),
            new MixtureComponentSpec(1, Quantiles(5)),
            new MixtureComponentSpec(1, new DistributionSpec("const", null, null, null, null)));

        // Act
        IReadOnlyList<string> paths = Errors(() => DistributionFactory.Create(spec, SpecPath));

        // Assert
        paths.ShouldBe([SpecPath + ".components[0].weight", SpecPath + ".components[1].distribution.knots", SpecPath + ".components[2].distribution.value"]);
    }

    [Fact]
    public void GivenZeroWeightComponents_WhenSampledAcrossUnitInterval_ThenOnlyPositiveComponentDrawn()
    {
        // Arrange
        IDistribution mixture = DistributionFactory.Create(
            Mixture(
                new MixtureComponentSpec(0, Const(-5)),
                new MixtureComponentSpec(2, Quantiles(0, 10)),
                new MixtureComponentSpec(0, Const(99))),
            SpecPath);

        // Act
        double[] samples = [mixture.Sample(0.0), mixture.Sample(0.5), mixture.Sample(Math.BitDecrement(1.0)), mixture.Sample(1.0)];

        // Assert
        samples.ShouldAllBe(sample => sample >= 0 && sample <= 10);
        samples[1].ShouldBe(5.0);
    }

    [Fact]
    public void GivenOnlyZeroWeights_WhenCreated_ThenErrorAtComponents() =>
        Errors(() => DistributionFactory.Create(Mixture(new MixtureComponentSpec(0, Const(1)), new MixtureComponentSpec(0, Const(2))), SpecPath))
            .ShouldBe([SpecPath + ".components"]);

    [Fact]
    public void GivenNullFamily_WhenCreatedCategorical_ThenSameWordingAsNumeric()
    {
        // Arrange
        DistributionSpec spec = new(null!, null, null, null, null);

        // Act
        ModelError categorical = Should.Throw<ModelValidationException>(() => DistributionFactory.CreateCategorical(spec, SpecPath)).Errors.Single();
        ModelError numeric = Should.Throw<ModelValidationException>(() => DistributionFactory.Create(spec, SpecPath)).Errors.Single();

        // Assert
        categorical.ShouldBe(numeric);
        categorical.Message.ShouldBe("A distribution requires a family.");
    }

    [Fact]
    public void GivenInvalidNumbers_WhenReported_ThenMessagesUseInvariantCulture()
    {
        // Arrange
        CultureInfo original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            // Act
            string[] messages =
            [
                .. Should.Throw<ModelValidationException>(() => Q([0, 2.5, 1.5])).Errors.Select(e => e.Message),
                .. Should.Throw<ModelValidationException>(() => Categorical(["a:-0.5"])).Errors.Select(e => e.Message),
                .. Should.Throw<ModelValidationException>(() => DistributionFactory.Create(Mixture(new MixtureComponentSpec(-0.5, Const(1))), SpecPath)).Errors.Select(e => e.Message),
            ];

            // Assert
            messages.ShouldBe([
                "Knots must be non-decreasing but 1.5 follows 2.5.",
                "Weights must be finite and at least 0 but is -0.5.",
                "Component weights must be finite and at least 0 but is -0.5.",
            ]);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void GivenEmptyMixture_WhenCreated_ThenErrorAtComponents() =>
        Errors(() => DistributionFactory.Create(Mixture(), SpecPath)).ShouldBe([SpecPath + ".components"]);

    [Fact]
    public void GivenErrors_WhenThrown_ThenMessageListsPathAndMessagePerLine()
    {
        // Act
        ModelValidationException exception = Should.Throw<ModelValidationException>(() => Q([2, 1, 0]));

        // Assert
        exception.Errors.Count.ShouldBe(2);
        foreach (ModelError error in exception.Errors)
        {
            exception.Message.Split('\n').ShouldContain($"{error.JsonPath}: {error.Message}");
        }
    }

    private static IDistribution Q(double[] knots) => DistributionFactory.Create(Quantiles(knots), SpecPath);

    private static DistributionSpec Quantiles(params double[] knots) => new("quantiles", null, knots, null, null);

    private static DistributionSpec Mixture(params MixtureComponentSpec[] components) => new("mixture", null, null, null, components);

    private static DistributionSpec Const(double value) => new("const", value, null, null, null);

    private static DistributionSpec CategoricalSpec(string[] pairs)
    {
        Dictionary<string, double> weights = new(StringComparer.Ordinal);
        foreach (string pair in pairs)
        {
            int colon = pair.LastIndexOf(':');
            weights.Add(pair[..colon], double.Parse(pair[(colon + 1)..], CultureInfo.InvariantCulture));
        }

        return new DistributionSpec("categorical", null, null, weights, null);
    }

    private static ICategoricalDistribution Categorical(string[] pairs) => DistributionFactory.CreateCategorical(CategoricalSpec(pairs), SpecPath);

    private static string[] Picks(string[] pairs)
    {
        ICategoricalDistribution categorical = Categorical(pairs);
        return [.. Enumerable.Range(0, 1_000).Select(i => categorical.Pick(Draw(i)))];
    }

    private static double SpikeShare(double bodyWeight, double spikeWeight, double sentinel, int draws)
    {
        IDistribution mixture = DistributionFactory.Create(
            Mixture(
                new MixtureComponentSpec(bodyWeight, Quantiles(0, 50, 100)),
                new MixtureComponentSpec(spikeWeight, new DistributionSpec("const", sentinel, null, null, null))),
            SpecPath);
        int spikes = Enumerable.Range(0, draws).Count(i => mixture.Sample(Draw(i)) == sentinel);
        return spikes / (double)draws;
    }

    private static IReadOnlyList<string> Errors(Func<object> create) =>
        [.. Should.Throw<ModelValidationException>(create).Errors.Select(error => error.JsonPath)];

    private static double Draw(int i) => KeyedRandom.Uniform(new DrawKey(2026, 0, ProviderIds.Skeleton, 0x7E57, (ulong)i));
}
