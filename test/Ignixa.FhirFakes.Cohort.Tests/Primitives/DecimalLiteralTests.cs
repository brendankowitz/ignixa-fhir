// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Primitives;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Primitives;

public class DecimalLiteralTests
{
    [Theory]
    [InlineData(123, 1, "12.300000000000002")]
    [InlineData(100, 0, "100.00000000000001")]
    [InlineData(-2, 0, "-1.9999999999999998")]
    [InlineData(1, 1, "0.10000000000000002")]
    [InlineData(999999, 0, "999999.0000000001")]
    [InlineData(1, 5, "1.0000000000000003E-05")]
    public void GivenFloatNoise_WhenFormatted_ThenShortestRoundTripOfNextDouble(long units, byte scale, string expected) =>
        Text(DecimalLiteral.WithFloatNoise(new ScaledDecimal(units, scale))).ShouldBe(expected);

    [Theory]
    [InlineData(123, 1, "12.3")]
    [InlineData(-7, 0, "-7")]
    [InlineData(0, 2, "0.00")]
    public void GivenExactValue_WhenFormatted_ThenScaledDigits(long units, byte scale, string expected) =>
        Text(new ScaledDecimal(units, scale)).ShouldBe(expected);

    [Fact]
    public void GivenZero_WhenNoised_ThenThrows() =>
        Should.Throw<ArgumentOutOfRangeException>(() => DecimalLiteral.WithFloatNoise(new ScaledDecimal(0, 3)));

    [Fact]
    public void GivenLongestNoisyValue_WhenFormatted_ThenFitsMaxFormattedLength()
    {
        // Arrange: the most negative units at the largest scale, and a value whose noise needs an exponent.
        DecimalLiteral[] literals =
        [
            DecimalLiteral.WithFloatNoise(new ScaledDecimal(long.MinValue, ScaledDecimal.MaxScale)),
            DecimalLiteral.WithFloatNoise(new ScaledDecimal(-123456789012345678, ScaledDecimal.MaxScale)),
            DecimalLiteral.WithFloatNoise(new ScaledDecimal(long.MaxValue, 0)),
        ];

        // Act / Assert
        literals.ShouldAllBe(literal => Text(literal).Length <= DecimalLiteral.MaxFormattedLength);
    }

    [Fact]
    public void GivenTooSmallDestination_WhenNoisyFormatted_ThenThrows() =>
        Should.Throw<ArgumentException>(() => DecimalLiteral.WithFloatNoise(new ScaledDecimal(123, 1)).Format(new byte[4]));

    private static string Text(DecimalLiteral literal)
    {
        var buffer = new byte[DecimalLiteral.MaxFormattedLength];
        return Encoding.ASCII.GetString(buffer, 0, literal.Format(buffer));
    }
}
