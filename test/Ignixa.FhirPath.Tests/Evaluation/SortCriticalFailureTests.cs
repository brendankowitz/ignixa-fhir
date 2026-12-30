// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics;
using Ignixa.Abstractions;
using Ignixa.FhirPath.Evaluation;
using Ignixa.FhirPath.Evaluation.Functions;
using Ignixa.FhirPath.Parser;
using Ignixa.FhirPath.Tests.TestHelpers;
using Shouldly;

namespace Ignixa.FhirPath.Tests.Evaluation;

/// <summary>
/// A sort wraps whatever its comparer throws in an <see cref="InvalidOperationException"/>. Memory or stack exhaustion
/// while a comparison reads a key's properties has to leave <c>sort()</c> as itself: hosts decide by type whether a
/// failure may be turned into a result, and the wrapper made these look like one that may.
/// </summary>
public class SortCriticalFailureTests
{
    private readonly FhirPathParser _parser = new();
    private readonly FhirPathEvaluator _evaluator = new();

    public static TheoryData<Exception, string> CriticalFailures()
    {
        var data = new TheoryData<Exception, string>();
        foreach (var expression in new[] { "children().sort()", "children().sort($this)", "children().sort(-$this)" })
        {
            data.Add(new InsufficientExecutionStackException("synthetic"), expression);
            data.Add(new OutOfMemoryException("synthetic"), expression);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(CriticalFailures))]
    public void GivenAKeyThatExhaustsMemoryOrStackWhenCompared_WhenSorting_ThenTheFailurePropagatesAsItself(Exception failure, string expression)
    {
        // Arrange
        var root = new TreeElement("root", "BackboneElement", null, [new FailsWhenCompared("b", failure), new FailsWhenCompared("a", failure)]);
        var parsed = _parser.Parse(expression);

        // Act
        var thrown = Should.Throw<Exception>(() => _evaluator.Evaluate(root, parsed).ToList());

        // Assert - the same instance, raised from inside the comparer rather than while the keys were read.
        thrown.ShouldBeSameAs(failure);
        thrown.StackTrace.ShouldNotBeNull().ShouldContain(nameof(ValueOrdering.SortComparer));
    }

    [Fact]
    public void GivenKeysOfTypesWithNoOrdering_WhenSorting_ThenItIsStillAnEvaluationError()
    {
        // Arrange - a guard: the comparer's own errors keep the type that says the expression is at fault.
        var parsed = _parser.Parse("(1 | 'a').sort()");

        // Act & Assert
        Should.Throw<FhirPathEvaluationException>(() => _evaluator.Evaluate(FunctionHelpers.CreateInteger(0), parsed).ToList())
            .InnerException.ShouldBeOfType<InvalidOperationException>();
    }

    /// <summary>
    /// A string element whose value reads normally while the sort evaluates and charges for its keys, and fails when
    /// the sort's comparer reads it.
    /// </summary>
    private sealed class FailsWhenCompared(string value, Exception failure) : IElement
    {
        public string Name => "item";

        public string InstanceType => "string";

        public object? Value => IsBeingCompared() ? throw failure : value;

        public string Location => "item";

        public IType? Type => null;

        public bool HasPrimitiveValue => true;

        public IReadOnlyList<IElement> Children(string? name = null) => [];

        public T? Meta<T>() where T : class => null;

        private static bool IsBeingCompared() =>
            new StackTrace().GetFrames().Any(frame => frame.GetMethod()?.DeclaringType == typeof(ValueOrdering.SortComparer));
    }
}
