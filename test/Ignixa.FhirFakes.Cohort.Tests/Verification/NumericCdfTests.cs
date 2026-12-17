// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Verification;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Verification;

public class NumericCdfTests
{
    [Fact]
    public void GivenOneTableTwice_WhenCompared_ThenDistanceIsZero()
    {
        // Arrange
        NumericCdf table = NumericCdf.Of(Quantiles(1, 2, 2, 5, 9));

        // Act
        double distance = NumericCdf.KolmogorovSmirnov(table, table, tolerance: 0);

        // Assert
        distance.ShouldBe(0);
    }

    [Fact]
    public void GivenUniformAndItsShiftByHalfItsWidth_WhenCompared_ThenDistanceIsOneHalf()
    {
        // Act
        double distance = NumericCdf.KolmogorovSmirnov(NumericCdf.Of(Quantiles(0, 1)), NumericCdf.Of(Quantiles(0.5, 1.5)), tolerance: 0);

        // Assert
        distance.ShouldBe(0.5, 1e-12);
    }

    [Fact]
    public void GivenTwoDifferentConstants_WhenCompared_ThenDistanceIsOne()
    {
        // Act
        double distance = NumericCdf.KolmogorovSmirnov(NumericCdf.Of(Const(3)), NumericCdf.Of(Const(4)), tolerance: 0);

        // Assert
        distance.ShouldBe(1);
    }

    [Fact]
    public void GivenAUniformAndItsValuesRoundedToIntegers_WhenComparedWithHalfAUnitOfTolerance_ThenDistanceIsZero()
    {
        // Arrange: round(U[0, 10]) puts 0.05 on 0 and on 10 and 0.1 on each integer between.
        NumericCdf uniform = NumericCdf.Of(Quantiles(0, 10));
        NumericCdf rounded = NumericCdf.Of(new DistributionSpec(
            DistributionFactory.MixtureFamily,
            Value: null,
            Knots: null,
            Weights: null,
            [.. Enumerable.Range(0, 11).Select(k => new MixtureComponentSpec(k is 0 or 10 ? 0.05 : 0.1, Const(k)))]));

        // Act
        double strict = NumericCdf.KolmogorovSmirnov(uniform, rounded, tolerance: 0);
        double tolerant = NumericCdf.KolmogorovSmirnov(uniform, rounded, tolerance: 0.5);

        // Assert
        strict.ShouldBe(0.05, 1e-12);
        tolerant.ShouldBe(0, 1e-12);
    }

    [Fact]
    public void GivenATableScaledByTwo_WhenComparedWithTheDoubledTable_ThenDistanceIsZero()
    {
        // Act
        double distance = NumericCdf.KolmogorovSmirnov(NumericCdf.Of(Quantiles(1, 4, 8)).Scaled(2), NumericCdf.Of(Quantiles(2, 8, 16)), tolerance: 0);

        // Assert
        distance.ShouldBe(0, 1e-12);
    }

    [Fact]
    public void GivenATableCappedBelowItsTop_WhenEvaluated_ThenTheMassAboveTheCapSitsAtTheCap()
    {
        // Act
        NumericCdf capped = NumericCdf.Of(Quantiles(0, 10)).CappedAt(4);

        // Assert
        capped.Below(4).ShouldBe(0.4, 1e-12);
        capped.At(4).ShouldBe(1);
    }

    [Fact]
    public void GivenTwoIndependentUniforms_WhenTheirMinimumIsEvaluated_ThenItIsOneMinusTheProductOfTheirSurvivals()
    {
        // Act
        NumericCdf minimum = NumericCdf.Of(Quantiles(0, 1)).MinimumWith(NumericCdf.Of(Quantiles(0, 2)));

        // Assert: 1 - (1 - 0.5)(1 - 0.25).
        minimum.At(0.5).ShouldBe(0.625, 1e-12);
    }

    private static DistributionSpec Quantiles(params double[] knots) =>
        new(DistributionFactory.QuantilesFamily, Value: null, knots, Weights: null, Components: null);

    private static DistributionSpec Const(double value) =>
        new(DistributionFactory.ConstFamily, value, Knots: null, Weights: null, Components: null);
}
