// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Primitives;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Primitives;

public class ScaledDecimalTests
{
    [Theory]
    [InlineData(1.25, 1, "1.3")]
    [InlineData(-0.04, 1, "0.0")]
    [InlineData(12.0, 0, "12")]
    [InlineData(0.125, 2, "0.13")]
    [InlineData(-1.25, 1, "-1.3")]
    [InlineData(2.5, 0, "3")]
    [InlineData(-2.5, 0, "-3")]
    [InlineData(-0.0, 1, "0.0")]
    [InlineData(0.0, 2, "0.00")]
    [InlineData(0.001, 3, "0.001")]
    [InlineData(-0.001, 3, "-0.001")]
    [InlineData(123.456, 2, "123.46")]
    [InlineData(-7.0, 2, "-7.00")]
    [InlineData(98.6, 1, "98.6")]
    public void GivenValue_WhenRoundedAndFormatted_ThenText(double v, byte s, string e) => Fmt(ScaledDecimal.Round(v, s)).ShouldBe(e);

    [Fact]
    public void GivenMidpoint_WhenRounded_ThenUnitsAwayFromZero()
    {
        // Act
        ScaledDecimal positive = ScaledDecimal.Round(1.25, 1);
        ScaledDecimal negative = ScaledDecimal.Round(-1.25, 1);

        // Assert
        positive.ShouldBe(new ScaledDecimal(13, 1));
        negative.ShouldBe(new ScaledDecimal(-13, 1));
    }

    [Fact]
    public void GivenInt64MinUnits_WhenFormatted_ThenFullMagnitude() =>
        Fmt(new ScaledDecimal(long.MinValue, 2)).ShouldBe("-92233720368547758.08");

    [Fact]
    public void GivenMaxScale_WhenFormatted_ThenLeadingZeroAndEighteenFractionDigits() =>
        Fmt(new ScaledDecimal(5, ScaledDecimal.MaxScale)).ShouldBe("0.000000000000000005");

    [Fact]
    public void GivenExactDestination_WhenFormatted_ThenReturnsBytesWritten()
    {
        // Arrange
        byte[] destination = new byte[6];

        // Act
        int written = new ScaledDecimal(-1234, 2).Format(destination);

        // Assert
        written.ShouldBe(6);
        Encoding.ASCII.GetString(destination).ShouldBe("-12.34");
    }

    [Fact]
    public void GivenDestinationTooSmall_WhenFormatted_ThenArgumentException() =>
        Should.Throw<ArgumentException>(() => new ScaledDecimal(-1234, 2).Format(new byte[5])).ParamName.ShouldBe("destination");

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void GivenNonFiniteValue_WhenRounded_ThenArgumentOutOfRange(double value) =>
        Should.Throw<ArgumentOutOfRangeException>(() => ScaledDecimal.Round(value, 1)).ParamName.ShouldBe("value");

    [Theory]
    [InlineData(1e19, 0)]
    [InlineData(-1e19, 0)]
    [InlineData(1e2, 17)]
    public void GivenScaledValueBeyondInt64_WhenRounded_ThenArgumentOutOfRange(double value, byte scale) =>
        Should.Throw<ArgumentOutOfRangeException>(() => ScaledDecimal.Round(value, scale)).ParamName.ShouldBe("value");

    [Fact]
    public void GivenScaleAboveMax_WhenRounded_ThenArgumentOutOfRange() =>
        Should.Throw<ArgumentOutOfRangeException>(() => ScaledDecimal.Round(1.0, ScaledDecimal.MaxScale + 1)).ParamName.ShouldBe("scale");

    [Fact]
    public void GivenScaleAboveMax_WhenConstructed_ThenArgumentOutOfRange() =>
        Should.Throw<ArgumentOutOfRangeException>(() => new ScaledDecimal(1, ScaledDecimal.MaxScale + 1));

    [Theory]
    [InlineData(1e19, 0)]
    [InlineData(1e2, 17)]
    [InlineData(double.NaN, 1)]
    [InlineData(double.PositiveInfinity, 1)]
    public void GivenUnrepresentableValue_WhenTryRounded_ThenFalse(double value, byte scale) =>
        ScaledDecimal.TryRound(value, scale, out _).ShouldBeFalse();

    [Fact]
    public void GivenRepresentableValue_WhenTryRounded_ThenEqualsRound()
    {
        // Act
        bool rounded = ScaledDecimal.TryRound(-1.25, 1, out ScaledDecimal value);

        // Assert
        rounded.ShouldBeTrue();
        value.ShouldBe(ScaledDecimal.Round(-1.25, 1));
    }

    [Theory]
    [InlineData(999999, 0, 51, 1, 1)]
    [InlineData(51, 1, 5, 0, 1)]
    [InlineData(50, 1, 5, 0, 0)]
    [InlineData(-1, 18, 0, 0, -1)]
    [InlineData(long.MinValue, 18, long.MaxValue, 0, -1)]
    [InlineData(745, 2, 746, 2, -1)]
    public void GivenValuesAtAnyScales_WhenCompared_ThenExactOrder(long units, byte scale, long otherUnits, byte otherScale, int expected)
    {
        // Act
        int order = new ScaledDecimal(units, scale).CompareTo(new ScaledDecimal(otherUnits, otherScale));

        // Assert
        Math.Sign(order).ShouldBe(expected);
        Math.Sign(new ScaledDecimal(otherUnits, otherScale).CompareTo(new ScaledDecimal(units, scale))).ShouldBe(-expected);
    }

    [Theory]
    [InlineData(123, 1, 12.3)]
    [InlineData(-5, 18, -5e-18)]
    [InlineData(999999, 0, 999999.0)]
    public void GivenValue_WhenConvertedToDouble_ThenNearestDouble(long units, byte scale, double expected) =>
        new ScaledDecimal(units, scale).ToDouble().ShouldBe(expected);

    [Fact]
    public void GivenEveryScale_WhenExtremeUnitsFormatted_ThenWithinMaxFormattedLength()
    {
        // Act
        int longest = Enumerable.Range(0, ScaledDecimal.MaxScale + 1)
            .SelectMany(scale => new[] { new ScaledDecimal(long.MinValue, (byte)scale), new ScaledDecimal(1, (byte)scale) })
            .Max(value => Fmt(value).Length);

        // Assert
        longest.ShouldBe(ScaledDecimal.MaxFormattedLength);
    }

    private static string Fmt(ScaledDecimal value)
    {
        Span<byte> buffer = stackalloc byte[32];
        int written = value.Format(buffer);
        return Encoding.ASCII.GetString(buffer[..written]);
    }
}
