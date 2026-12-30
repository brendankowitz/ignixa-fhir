// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirPath.Evaluation;
using Ignixa.FhirPath.Evaluation.Functions;
using Ignixa.FhirPath.Parser;
using Shouldly;

namespace Ignixa.FhirPath.Tests.Evaluation;

/// <summary>
/// A boundary decimal cannot hold is empty, as FHIRPath answers any arithmetic overflow, not a raw
/// <see cref="OverflowException"/>.
/// </summary>
public class BoundaryOverflowTests
{
    private readonly FhirPathParser _parser = new();
    private readonly FhirPathEvaluator _evaluator = new();

    [Fact]
    public void GivenAValueNearDecimalsLimit_WhenItsLowBoundaryAtAHighPrecisionIsRequested_ThenTheResultIsEmpty()
    {
        // Arrange: scaling the value by 10^28 overflows decimal.
        const string expression = "79228162514264337593543950.335.lowBoundary(28)";

        // Act
        var result = _evaluator.Evaluate(FunctionHelpers.CreateInteger(0), _parser.Parse(expression), new EvaluationContext()).ToList();

        // Assert
        result.ShouldBeEmpty();
    }
    [Theory]
    [InlineData("1.highBoundary(29)")]
    [InlineData("1.highBoundary(31)")]
    [InlineData("1.5.highBoundary(29)")]
    [InlineData("1.5.highBoundary(31)")]
    [InlineData("1.5 'mg'.highBoundary(29)")]
    public void GivenAPrecisionBeyondWhatADecimalHolds_WhenAHighBoundaryIsRequested_ThenTheResultIsEmpty(string expression)
    {
        // Act
        var result = Evaluate(expression);

        // Assert
        result.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("1.highBoundary(28)", "1.5000000000000000000000000000")]
    [InlineData("1.5.highBoundary(28)", "1.5500000000000000000000000000")]
    public void GivenTheHighestPrecisionADecimalHolds_WhenAHighBoundaryIsRequested_ThenItIsReturned(string expression, string expected)
    {
        // Act
        var result = Evaluate(expression);

        // Assert
        result.ShouldHaveSingleItem().Value.ShouldBe(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));
    }

    private List<Ignixa.Abstractions.IElement> Evaluate(string expression) =>
        _evaluator.Evaluate(FunctionHelpers.CreateInteger(0), _parser.Parse(expression), new EvaluationContext()).ToList();
}
