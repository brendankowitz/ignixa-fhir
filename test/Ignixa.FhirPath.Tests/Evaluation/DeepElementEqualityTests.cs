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
/// Element equality recurses into children. A host can build trees far deeper than any parsed resource, so the
/// recursion has to fail catchably rather than overflow the stack.
/// </summary>
public class DeepElementEqualityTests
{
    [Fact]
    public void GivenElementsNestedDeeperThanTheStackAllows_WhenCompared_ThenInsufficientExecutionStackIsThrown()
    {
        // Arrange
        var left = TreeElement.Chain(100_000, "x");
        var right = TreeElement.Chain(100_000, "x");

        // Act & Assert
        Should.Throw<InsufficientExecutionStackException>(
            () => StackSizedThread.Run(() => FunctionHelpers.AreElementsEqual(left, right), maxStackSize: 1024 * 1024));
    }

    [Fact]
    public void GivenModeratelyNestedElements_WhenCompared_ThenTheyCompareByValue()
    {
        // Arrange
        var left = TreeElement.Chain(200, "x");
        var same = TreeElement.Chain(200, "x");
        var different = TreeElement.Chain(200, "y");

        // Act
        var equal = StackSizedThread.Run(() => FunctionHelpers.AreElementsEqual(left, same), maxStackSize: 1024 * 1024);
        var unequal = StackSizedThread.Run(() => FunctionHelpers.AreElementsEqual(left, different), maxStackSize: 1024 * 1024);

        // Assert
        equal.ShouldBeTrue();
        unequal.ShouldBeFalse();
    }
    [Fact]
    public void GivenAChainOfComplexValueChildrenDeeperThanTheStackAllows_WhenKeyed_ThenKeyingStopsAtTheHashDepth()
    {
        // Arrange
        var element = Parent(ValueChain(100_000, leaf: 1m));
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None);

        // Act
        var keyed = StackSizedThread.Run(() => ElementEqualityKey.TryGetKey(element, budget, out _), maxStackSize: 1024 * 1024);

        // Assert
        keyed.ShouldBeTrue();
    }

    [Fact]
    public void GivenAChainOfComplexValueChildrenDeeperThanTheStackAllows_WhenDistinctEvaluatedThroughPublicEvaluator_ThenItCompletesWithoutStackOverflow()
    {
        // Arrange
        var element = Parent(ValueChain(100_000, leaf: 1m));
        var context = new EvaluationContext().WithEnvironmentVariable("a", element);

        // Act
        var result = StackSizedThread.Run(
            () => new FhirPathEvaluator()
                .Evaluate(new TreeElement("root", "BackboneElement", null, []), new FhirPathParser().Parse("%a.distinct()"), context)
                .ToList(),
            maxStackSize: 1024 * 1024);

        // Assert
        result.Count.ShouldBe(1);
    }

    [Fact]
    public void GivenAChainOfComplexValueChildren_WhenKeyedUnderASmallBudget_ThenOnlyTheLevelsAboveTheCutoffAreCharged()
    {
        // Arrange
        var element = Parent(ValueChain(5_000, leaf: 1m));
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default with { MaxSteps = 1_000 }, CancellationToken.None);

        // Act
        var keyed = ElementEqualityKey.TryGetKey(element, budget, out _);

        // Assert
        keyed.ShouldBeTrue();
    }

    [Fact]
    public void GivenDeepParentsDifferingOnlyBelowTheCutoff_WhenKeyed_ThenTheyShareAKeyButStayDistinct()
    {
        // Arrange
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None);
        var left = Parent(ValueChain(200, leaf: 1m));
        var equal = Parent(ValueChain(200, leaf: 1m));
        var differentLeaf = Parent(ValueChain(200, leaf: 2m));
        var index = new ElementEqualityIndex(budget);

        // Act
        ElementEqualityKey.TryGetKey(left, budget, out var leftKey).ShouldBeTrue();
        ElementEqualityKey.TryGetKey(differentLeaf, budget, out var differentKey).ShouldBeTrue();
        var added = StackSizedThread.Run(
            () => (index.AddIfAbsent(left), index.AddIfAbsent(equal), index.AddIfAbsent(differentLeaf)),
            maxStackSize: 1024 * 1024);

        // Assert
        differentKey.ShouldBe(leftKey);
        added.ShouldBe((true, false, true));
    }

    [Fact]
    public void GivenParentsDifferingAboveTheCutoff_WhenKeyed_ThenTheirKeysDiffer()
    {
        // Arrange
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None);
        var left = new TreeElement("item", "BackboneElement", null, [new TreeElement("code", "string", "a", []), ValueChain(20, 1m)]);
        var right = new TreeElement("item", "BackboneElement", null, [new TreeElement("code", "string", "b", []), ValueChain(20, 1m)]);

        // Act
        ElementEqualityKey.TryGetKey(left, budget, out var leftKey).ShouldBeTrue();
        ElementEqualityKey.TryGetKey(right, budget, out var rightKey).ShouldBeTrue();

        // Assert
        rightKey.ShouldNotBe(leftKey);
    }

    [Theory]
    [InlineData("%a.subsetOf(%b)")]
    [InlineData("%a.supersetOf(%b)")]
    public void GivenEqualTreesDeeperThanTheStackAllows_WhenASetOperatorComparesThem_ThenInsufficientExecutionStackIsThrown(string expression)
    {
        // Arrange
        var context = WithOperands(TreeElement.Chain(100_000, "x"), TreeElement.Chain(100_000, "x"));

        // Act & Assert
        Should.Throw<InsufficientExecutionStackException>(
            () => StackSizedThread.Run(() => Evaluate(expression, context), maxStackSize: 1024 * 1024));
    }

    [Theory]
    [InlineData("%a.subsetOf(%b)")]
    [InlineData("%a.supersetOf(%b)")]
    public void GivenWideElementsWithDifferentChildNames_WhenASetOperatorComparesThemUnderASmallBudget_ThenTheBudgetStopsIt(string expression)
    {
        // Arrange
        var left = Wide("a", 500);
        var right = Wide("b", 500);
        var context = WithOperands(left, right) with { Limits = FhirPathEvaluationLimits.Default with { MaxSteps = 750 } };

        // Act & Assert
        Should.Throw<FhirPathResourceLimitExceededException>(() => Evaluate(expression, context));
    }

    [Theory]
    [InlineData("%a.subsetOf(%b)", "x", "x", true)]
    [InlineData("%a.supersetOf(%b)", "x", "x", true)]
    [InlineData("%a.subsetOf(%b)", "x", "y", false)]
    [InlineData("%a.supersetOf(%b)", "x", "y", false)]
    public void GivenShallowComplexElements_WhenASetOperatorComparesThem_ThenItAnswersByStructure(string expression, string leftLeaf, string rightLeaf, bool expected)
    {
        // Arrange
        var context = WithOperands(TreeElement.Chain(3, leftLeaf), TreeElement.Chain(3, rightLeaf));

        // Act
        var result = Evaluate(expression, context);

        // Assert
        result.ShouldBe(expected);
    }

    private static EvaluationContext WithOperands(IElement left, IElement right) =>
        new EvaluationContext().WithEnvironmentVariable("a", left).WithEnvironmentVariable("b", right);

    private static bool Evaluate(string expression, EvaluationContext context) =>
        (bool)new FhirPathEvaluator()
            .Evaluate(new TreeElement("root", "BackboneElement", null, []), new FhirPathParser().Parse(expression), context)
            .Single()
            .Value!;

    private static IElement Wide(string prefix, int width) =>
        new TreeElement(
            "item",
            "BackboneElement",
            null,
            Enumerable.Range(0, width).Select(i => (IElement)new TreeElement(prefix + i, "string", "v", [])).ToList());

    private static IElement Parent(IElement child) => new TreeElement("item", "BackboneElement", null, [child]);

    /// <summary>
    /// <paramref name="depth"/> complex <c>value</c> children nested in one another, each shaped like a quantity
    /// whose magnitude is the next.
    /// </summary>
    private static IElement ValueChain(int depth, decimal leaf)
    {
        IElement current = new TreeElement("value", "decimal", leaf, []);
        for (var i = 0; i < depth; i++)
        {
            current = new TreeElement("value", "Element", null, [current]);
        }

        return current;
    }
}
