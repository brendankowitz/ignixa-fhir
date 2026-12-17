// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirPath.Evaluation;
using Ignixa.FhirPath.Evaluation.Functions;
using Ignixa.FhirPath.Parser;
using Ignixa.FhirPath.Tests.TestHelpers;
using Shouldly;

namespace Ignixa.FhirPath.Tests.Evaluation;

/// <summary>
/// Comparing two complex elements reads the children of both. That read is charged whether or not the comparison
/// goes on: two wide elements of different widths used to compare for free, through <c>=</c>, membership and
/// <c>~</c> alike.
/// </summary>
public class ComplexEqualityChildCostTests
{
    private const int LeftChildren = 600;
    private const int RightChildren = 500;

    private readonly FhirPathParser _parser = new();
    private readonly FhirPathEvaluator _evaluator = new();

    [Theory]
    [InlineData("%left = %right")]
    [InlineData("%left != %right")]
    [InlineData("%left in %right")]
    [InlineData("%right contains %left")]
    [InlineData("%left ~ %right")]
    [InlineData("%left !~ %right")]
    public void GivenComplexElementsOfDifferentWidths_WhenComparedWithFewerStepsThanTheirChildren_ThenTheBudgetIsExceeded(string expression)
    {
        // Arrange - 1,100 children between them, against 1,000 steps.
        var context = Context(maxSteps: 1_000);

        // Act & Assert
        Should.Throw<FhirPathResourceLimitExceededException>(() => Evaluate(expression, context))
            .Message.ShouldContain("step budget");
    }

    [Theory]
    [InlineData("%left = %right", false)]
    [InlineData("%left != %right", true)]
    [InlineData("%left in %right", false)]
    [InlineData("%right contains %left", false)]
    [InlineData("%left ~ %right", false)]
    [InlineData("%left !~ %right", true)]
    public void GivenComplexElementsOfDifferentWidths_WhenComparedWithStepsForOneReadOfTheirChildren_ThenTheAnswerIsUnchanged(string expression, bool expected)
    {
        // Arrange - room for the 1,100 children once and the expression's own nodes, not for the children twice.
        var context = Context(maxSteps: 1_200);

        // Act
        var result = Evaluate(expression, context);

        // Assert
        result.Single().Value.ShouldBe(expected);
    }

    [Fact]
    public void GivenComplexElementsOfDifferentWidths_WhenCompared_ThenEveryChildOfBothIsCharged()
    {
        // Arrange
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None);

        // Act
        var equal = FunctionHelpers.AreElementsEqual(Wide(LeftChildren), Wide(RightChildren), budget);

        // Assert
        equal.ShouldBeFalse();
        budget.StepsTaken.ShouldBe(LeftChildren + RightChildren);
    }

    [Fact]
    public void GivenComplexElementsOfTheSameWidth_WhenCompared_ThenTheChargeIsTwoStepsAChildPair()
    {
        // Arrange - a guard: the charge for elements that go on to be compared child by child is unchanged.
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None);

        // Act
        var equal = FunctionHelpers.AreElementsEqual(Wide(RightChildren), Wide(RightChildren), budget);

        // Assert
        equal.ShouldBeTrue();
        budget.StepsTaken.ShouldBe(2 * RightChildren);
    }

    private static EvaluationContext Context(long maxSteps) =>
        new EvaluationContext { Limits = FhirPathEvaluationLimits.Default with { MaxSteps = maxSteps } }
            .WithEnvironmentVariable("left", Wide(LeftChildren))
            .WithEnvironmentVariable("right", Wide(RightChildren));

    private static IElement Wide(int children) =>
        new TreeElement(
            "item",
            "BackboneElement",
            null,
            Enumerable.Range(0, children).Select(IElement (i) => new TreeElement("leaf", "string", "x", [])).ToList());

    private List<IElement> Evaluate(string expression, EvaluationContext context) =>
        _evaluator.Evaluate(FunctionHelpers.CreateInteger(0), _parser.Parse(expression), context).ToList();
}
