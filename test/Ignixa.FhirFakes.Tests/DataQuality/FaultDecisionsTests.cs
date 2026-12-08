// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.DataQuality;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.DataQuality;

public class FaultDecisionsTests
{
    private const ulong Seed = 20261124;

    private const ulong KnownKey = 13796383444652251996;
    private const double KnownUniform = 0.9965044303175801;
    private const int KnownChoice = 306;
    private const double KnownDraw = 0.6729494537274012;

    [Fact]
    public void GivenFrozenConstants_WhenKeyedDecidedChosenAndDrawn_ThenKnownAnswers()
    {
        // Arrange: these values feed pinned cohort output and must never change.
        var decisions = new FaultDecisions(Seed);

        // Act
        ulong key = FaultDecisions.ResourceKey(1, 7, "0:12");

        // Assert
        key.ShouldBe(KnownKey);
        decisions.Uniform(key, FaultKind.UnitVariant).ShouldBe(KnownUniform);
        decisions.Choose(key, FaultKind.UnitVariant, 1_000).ShouldBe(KnownChoice);
        decisions.Draw(key, FaultKind.DuplicateIdentifier).ShouldBe(KnownDraw);
    }

    [Fact]
    public void GivenProbabilityZeroOrOne_WhenDecided_ThenNeverOrAlways()
    {
        // Arrange
        var decisions = new FaultDecisions(Seed);

        // Act / Assert
        Keys(10_000).ShouldAllBe(key => !decisions.Decide(key, FaultKind.MissingUnit, 0) && decisions.Decide(key, FaultKind.MissingUnit, 1));
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    public void GivenProbabilityOutsideUnitInterval_WhenDecided_ThenThrows(double probability) =>
        Should.Throw<ArgumentOutOfRangeException>(() => new FaultDecisions(Seed).Decide(1, FaultKind.MissingUnit, probability));

    [Theory]
    [InlineData(-1)]
    [InlineData(15)]
    [InlineData(99)]
    public void GivenUndefinedFaultKind_WhenDecidedChosenOrDrawn_ThenThrows(int value)
    {
        // Arrange
        var decisions = new FaultDecisions(Seed);
        var fault = (FaultKind)value;

        // Act / Assert
        Should.Throw<ArgumentOutOfRangeException>(() => decisions.Decide(1, fault, 0)).ParamName.ShouldBe("fault");
        Should.Throw<ArgumentOutOfRangeException>(() => decisions.Choose(1, fault, 3)).ParamName.ShouldBe("fault");
        Should.Throw<ArgumentOutOfRangeException>(() => decisions.Draw(1, fault)).ParamName.ShouldBe("fault");
    }

    [Fact]
    public void GivenEveryDefinedFaultKind_WhenDecidedChosenAndDrawn_ThenAccepted()
    {
        // Arrange
        var decisions = new FaultDecisions(Seed);

        // Act / Assert
        foreach (FaultKind fault in Enum.GetValues<FaultKind>())
        {
            Should.NotThrow(() => (decisions.Decide(1, fault, 0.5), decisions.Choose(1, fault, 3), decisions.Draw(1, fault)));
        }
    }

    [Fact]
    public void GivenProbability0_05_WhenDecidedOver100k_ThenWithinBinomialBounds()
    {
        // Arrange
        const int Trials = 100_000;
        const double Probability = 0.05;
        var decisions = new FaultDecisions(Seed);

        // Act
        int faulted = Keys(Trials).Count(key => decisions.Decide(key, FaultKind.MissingUnit, Probability));

        // Assert
        Math.Abs(faulted - (Trials * Probability)).ShouldBeLessThan(5 * Math.Sqrt(Trials * Probability * (1 - Probability)));
    }

    [Fact]
    public void GivenSameInputs_WhenDecidedInAnyOrder_ThenEqual()
    {
        // Arrange
        var first = new FaultDecisions(Seed);
        var second = new FaultDecisions(Seed);
        ulong[] keys = Keys(10_000);

        // Act
        bool[] forward = [.. keys.Select(key => first.Decide(key, FaultKind.UnitVariant, 0.4))];
        bool[] backward = [.. Enumerable.Reverse(keys).Select(key => second.Decide(key, FaultKind.UnitVariant, 0.4)).Reverse()];

        // Assert
        backward.ShouldBe(forward);
        forward.ShouldContain(true);
        forward.ShouldContain(false);
    }

    [Fact]
    public void GivenOtherSeed_WhenDecided_ThenDecisionsDiffer()
    {
        // Arrange
        var first = new FaultDecisions(Seed);
        var second = new FaultDecisions(Seed + 1);

        // Act
        int differing = Keys(10_000).Count(key => first.Decide(key, FaultKind.UnitVariant, 0.5) != second.Decide(key, FaultKind.UnitVariant, 0.5));

        // Assert: independent fair coins differ about half the time.
        differing.ShouldBeInRange(4_500, 5_500);
    }

    [Fact]
    public void GivenHigherProbability_WhenDecided_ThenFaultedSetGrowsMonotonically()
    {
        // Arrange
        var decisions = new FaultDecisions(Seed);

        // Act / Assert
        Keys(10_000).ShouldAllBe(key => !decisions.Decide(key, FaultKind.UnitVariant, 0.1) || decisions.Decide(key, FaultKind.UnitVariant, 0.3));
    }

    [Fact]
    public void GivenTwoFaultsOnSameResources_WhenDecided_ThenIndependent()
    {
        // Arrange
        const int Trials = 100_000;
        var decisions = new FaultDecisions(Seed);

        // Act
        int both = Keys(Trials).Count(key => decisions.Decide(key, FaultKind.UnitVariant, 0.5) && decisions.Decide(key, FaultKind.MissingUnit, 0.5));

        // Assert
        Math.Abs(both - (Trials * 0.25)).ShouldBeLessThan(5 * Math.Sqrt(Trials * 0.25 * 0.75));
    }

    [Fact]
    public void GivenUniform_WhenSampled_ThenUsesFull53Bits()
    {
        // Arrange
        const double TwoTo53 = 9007199254740992.0;
        var decisions = new FaultDecisions(Seed);

        // Act
        double[] uniforms = [.. Keys(4_096).Select(key => decisions.Uniform(key, FaultKind.FloatNoise))];

        // Assert: every value is an integer multiple of 2^-53 below 1, and the lowest of the 53 bits varies.
        uniforms.ShouldAllBe(u => u >= 0 && u < 1 && u * TwoTo53 == Math.Floor(u * TwoTo53));
        uniforms.Count(u => (((ulong)(u * TwoTo53)) & 1) == 1).ShouldBeInRange(1_800, 2_300);
    }

    [Fact]
    public void GivenSameResource_WhenKeyed_ThenEqualAndDistinctFromNeighbours()
    {
        // Act
        ulong key = FaultDecisions.ResourceKey(1, 7, "0:12");

        // Assert
        FaultDecisions.ResourceKey(1, 7, "0:12").ShouldBe(key);
        FaultDecisions.ResourceKey(2, 7, "0:12").ShouldNotBe(key);
        FaultDecisions.ResourceKey(1, 8, "0:12").ShouldNotBe(key);
        FaultDecisions.ResourceKey(1, 7, "0:13").ShouldNotBe(key);
    }

    [Fact]
    public void GivenCount_WhenChosen_ThenInRangeAndUniform()
    {
        // Arrange
        var decisions = new FaultDecisions(Seed);

        // Act
        int[] choices = [.. Keys(30_000).Select(key => decisions.Choose(key, FaultKind.UnitVariant, 3))];

        // Assert
        choices.ShouldAllBe(choice => choice >= 0 && choice < 3);
        for (int choice = 0; choice < 3; choice++)
        {
            choices.Count(c => c == choice).ShouldBeInRange(9_500, 10_500);
        }

        Should.Throw<ArgumentOutOfRangeException>(() => decisions.Choose(1, FaultKind.UnitVariant, 0));
    }

    [Fact]
    public void GivenKeys_WhenDrawn_ThenUniformInUnitIntervalAndIndependentOfOtherFaultsAndSeeds()
    {
        // Arrange
        var decisions = new FaultDecisions(Seed);
        ulong[] keys = Keys(40_000);

        // Act
        double[] draws = [.. keys.Select(key => decisions.Draw(key, FaultKind.DuplicateIdentifier))];

        // Assert: four equal bins hold 10,000 ± 5 standard deviations each.
        draws.ShouldAllBe(draw => draw >= 0 && draw < 1);
        for (int bin = 0; bin < 4; bin++)
        {
            draws.Count(draw => (int)(draw * 4) == bin).ShouldBeInRange(9_570, 10_430);
        }

        keys.Count(key => decisions.Draw(key, FaultKind.ExactDuplicate) == decisions.Draw(key, FaultKind.DuplicateIdentifier)).ShouldBe(0);
        new FaultDecisions(Seed + 1).Draw(keys[0], FaultKind.DuplicateIdentifier).ShouldNotBe(draws[0]);
    }

    private static ulong[] Keys(int count) => [.. Enumerable.Range(0, count).Select(i => FaultDecisions.ResourceKey(1, i / 100, $"0:{i % 100}"))];
}
