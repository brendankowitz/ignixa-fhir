// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Determinism;

public class WeightedChoiceTests
{
    private static readonly WeightedChoice<string> Table = new([("a", 1), ("b", 0), ("c", 3), ("d", 0)]);

    [Theory]
    [InlineData(0.0, "a")]
    [InlineData(0.2499, "a")]
    [InlineData(0.25, "c")]
    [InlineData(0.9999999, "c")]
    [InlineData(1.0, "c")]
    public void GivenDraw_WhenPicked_ThenWeightsLaidOutInTableOrder(double u, string expected) => Table.Pick(u).ShouldBe(expected);

    [Fact]
    public void GivenDrawAboveShare_WhenTryPickPresent_ThenFalse() => Table.TryPickPresent(0.9, 0.5, out _).ShouldBeFalse();

    [Fact]
    public void GivenDrawBelowShare_WhenTryPickPresent_ThenScaledDrawPicks()
    {
        // Act
        bool present = Table.TryPickPresent(0.4, 0.5, out string? value);

        // Assert
        present.ShouldBeTrue();
        value.ShouldBe("c");
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-0.1)]
    [InlineData(1.5)]
    public void GivenDrawOutsideUnitInterval_WhenPicked_ThenThrows(double u) =>
        Should.Throw<ArgumentOutOfRangeException>(() => Table.Pick(u));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-0.5)]
    [InlineData(2.0)]
    public void GivenShareOutsideUnitInterval_WhenTryPickPresent_ThenThrows(double share) =>
        Should.Throw<ArgumentOutOfRangeException>(() => Table.TryPickPresent(0.1, share, out _));

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void GivenInvalidWeight_WhenConstructed_ThenThrows(double weight) =>
        Should.Throw<ArgumentException>(() => new WeightedChoice<string>([("a", 1), ("b", weight)]));

    [Fact]
    public void GivenAllZeroWeights_WhenConstructed_ThenThrows() =>
        Should.Throw<ArgumentException>(() => new WeightedChoice<string>([("a", 0)]));
}
