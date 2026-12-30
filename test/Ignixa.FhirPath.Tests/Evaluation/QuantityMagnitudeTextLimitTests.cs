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
/// A Quantity reads its magnitude from a <c>value</c> that arrived as text, and the hash a set operation buckets
/// its parent by classifies that same text. Both must apply one length limit: text one of them reads and the
/// other refuses makes two parents equal pairwise and distinct once indexed.
/// </summary>
public class QuantityMagnitudeTextLimitTests
{
    private readonly FhirPathParser _parser = new();
    private readonly FhirPathEvaluator _evaluator = new();

    [Theory]
    [InlineData(ValueOrdering.MaxNumericTextLength, true)]
    [InlineData(ValueOrdering.MaxNumericTextLength + 1, false)]
    [InlineData(302, false)]
    public void GivenParentsOfQuantitiesWithADecimalAndATextualMagnitude_WhenIndexed_ThenTheAnswerIsThePairwiseOne(
        int textLength,
        bool equal)
    {
        // Arrange: one, as a decimal and as text of the given length.
        var numeric = ParentOfQuantity(1m);
        var textual = ParentOfQuantity(OneAsTextOfLength(textLength));
        var context = new EvaluationContext()
            .WithEnvironmentVariable("numeric", numeric)
            .WithEnvironmentVariable("textual", textual);

        // Act
        var pairwise = FunctionHelpers.AreElementsEqual(numeric, textual);
        var unioned = Evaluate("(%numeric | %textual).count()", context);
        var reversed = Evaluate("(%textual | %numeric).count()", context);
        var intersected = Evaluate("%numeric.intersect(%textual).count()", context);
        var member = Evaluate("%textual in %numeric", context);

        // Assert
        pairwise.ShouldBe(equal);
        unioned.ShouldBe(equal ? 1 : 2);
        reversed.ShouldBe(equal ? 1 : 2);
        intersected.ShouldBe(equal ? 1 : 0);
        member.ShouldBe(equal);
    }

    [Fact]
    public void GivenAQuantityWhoseMagnitudeTextIsTooLong_WhenComparedWithItself_ThenItStillEqualsStructurally()
    {
        // Arrange: unreadable as a quantity, so the comparison falls back to its children.
        var first = ParentOfQuantity(OneAsTextOfLength(302));
        var second = ParentOfQuantity(OneAsTextOfLength(302));
        var context = new EvaluationContext()
            .WithEnvironmentVariable("a", first)
            .WithEnvironmentVariable("b", second);

        // Act
        var pairwise = FunctionHelpers.AreElementsEqual(first, second);
        var unioned = Evaluate("(%a | %b).count()", context);

        // Assert
        pairwise.ShouldBeTrue();
        unioned.ShouldBe(1);
    }

    private static string OneAsTextOfLength(int length) => "1." + new string('0', length - 2);

    private static IElement ParentOfQuantity(object magnitude) =>
        new TreeElement(
            "component",
            "BackboneElement",
            null,
            [
                new TreeElement(
                    "valueQuantity",
                    "Quantity",
                    null,
                    [
                        new TreeElement("value", magnitude is string ? "string" : "decimal", magnitude, []),
                        new TreeElement("code", "code", "mg", []),
                    ]),
            ]);

    private object? Evaluate(string expression, EvaluationContext context) =>
        _evaluator.Evaluate(FunctionHelpers.CreateInteger(0), _parser.Parse(expression), context).Single().Value;
}
