// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirPath.Evaluation;
using Ignixa.FhirPath.Parser;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Extensions;
using Shouldly;

namespace Ignixa.FhirPath.Tests.Evaluation;

/// <summary>
/// <see cref="TypedElementExtensions.Select"/> runs expressions the delegate compiler accepts as compiled delegates.
/// Each call meters its own evaluation under the context's limits and token, as the interpreter does.
/// </summary>
public class CompiledPathBudgetTests
{
    // 'where(... = ...)' is within the delegate compiler's forms; comparing two 20,000-character Strings charges
    // the budget for the text both sides read.
    private const string CompiledComparison = "component.where(code.text = code.text)";

    private static readonly IElement Observation = ResourceJsonNode
        .Parse("{\"resourceType\":\"Observation\",\"id\":\"o\",\"status\":\"final\",\"code\":{\"text\":\"x\"},\"component\":[{\"code\":{\"text\":\"" + new string('a', 20_000) + "\"}}]}")
        .ToElement(FhirVersion.R4.GetSchemaProvider());

    // Plain navigation, which the delegate compiler accepts; 5,000 children cross several cancellation checks.
    private const string CompiledNavigation = "name.given";

    private static readonly FhirPathDelegateCompiler Compiler = new(new FhirPathEvaluator());

    private static readonly IElement PatientWithManyGivenNames = ResourceJsonNode
        .Parse("{\"resourceType\":\"Patient\",\"id\":\"p\",\"name\":[{\"given\":["
            + string.Join(",", Enumerable.Range(0, 5_000).Select(i => $"\"g{i}\""))
            + "]}]}")
        .ToElement(FhirVersion.R4.GetSchemaProvider());

    // Long Strings of different lengths, so equality answers without reading them; only the operand-text charge
    // the interpreter makes for every comparison can make these comparisons cost what their text does.
    private static readonly IElement ObservationWithLongTexts = ResourceJsonNode
        .Parse("{\"resourceType\":\"Observation\",\"id\":\"o\",\"status\":\"final\",\"code\":{\"text\":\"" + new string('a', 20_000)
            + "\"},\"component\":[{\"code\":{\"text\":\"" + new string('a', 20_001) + "\"},\"valueString\":\"" + new string('a', 20_000) + "\"}]}")
        .ToElement(FhirVersion.R4.GetSchemaProvider());

    private static readonly IElement PatientWithTwoHundredGivenNames = ResourceJsonNode
        .Parse("{\"resourceType\":\"Patient\",\"id\":\"p\",\"name\":[{\"given\":["
            + string.Join(",", Enumerable.Range(0, 200).Select(i => $"\"g{i}\""))
            + "]}]}")
        .ToElement(FhirVersion.R4.GetSchemaProvider());

    public static TheoryData<string> LongTextComparisons => new()
    {
        "code.text < component.code.text",
        "code.text = component.code.text",
        "component.where(code.text = valueString)",
    };

    // Five chained where() and ofType() calls: navigation alone costs about 200 steps, the per-item work 1,000 or more.
    public static TheoryData<string> PerItemFilters => new()
    {
        "name.given" + string.Concat(Enumerable.Repeat(".where($this = $this)", 5)),
        "name.given" + string.Concat(Enumerable.Repeat(".ofType(string)", 5)),
    };

    [Theory]
    [MemberData(nameof(LongTextComparisons))]
    public void GivenALowStepLimit_WhenACompiledComparisonReadsLongText_ThenBothEnginesStop(string expression)
    {
        // Arrange
        var ast = new FhirPathParser().Parse(expression);
        var compiled = Compiler.TryCompile(ast);
        compiled.ShouldNotBeNull();
        var context = new EvaluationContext { Limits = FhirPathEvaluationLimits.Default with { MaxSteps = 1_000 } };

        // Act & Assert
        Should.Throw<FhirPathResourceLimitExceededException>(() => compiled(ObservationWithLongTexts, context).ToList());
        Should.Throw<FhirPathResourceLimitExceededException>(() => new FhirPathEvaluator().Evaluate(ObservationWithLongTexts, ast, context).ToList());
    }

    [Theory]
    [MemberData(nameof(LongTextComparisons))]
    public void GivenTheDefaultLimits_WhenACompiledComparisonReadsLongText_ThenItAnswersAsTheInterpreterDoes(string expression)
    {
        // Arrange
        var ast = new FhirPathParser().Parse(expression);
        var compiled = Compiler.TryCompile(ast).ShouldNotBeNull();
        var context = new EvaluationContext();

        // Act
        var compiledResult = compiled(ObservationWithLongTexts, context).Select(e => e.Value).ToList();
        var interpretedResult = new FhirPathEvaluator().Evaluate(ObservationWithLongTexts, ast, context).Select(e => e.Value).ToList();

        // Assert
        compiledResult.ShouldBe(interpretedResult);
    }

    [Theory]
    [MemberData(nameof(PerItemFilters))]
    public void GivenALowStepLimit_WhenCompiledFiltersWalkManyItems_ThenBothEnginesStop(string expression)
    {
        // Arrange
        var ast = new FhirPathParser().Parse(expression);
        var compiled = Compiler.TryCompile(ast);
        compiled.ShouldNotBeNull();
        var context = new EvaluationContext { Limits = FhirPathEvaluationLimits.Default with { MaxSteps = 600 } };
        var navigation = Compiler.TryCompile(new FhirPathParser().Parse(CompiledNavigation)).ShouldNotBeNull();

        // Act & Assert
        navigation(PatientWithTwoHundredGivenNames, context).Count().ShouldBe(200);
        Should.Throw<FhirPathResourceLimitExceededException>(() => compiled(PatientWithTwoHundredGivenNames, context).ToList());
        Should.Throw<FhirPathResourceLimitExceededException>(() => new FhirPathEvaluator().Evaluate(PatientWithTwoHundredGivenNames, ast, context).ToList());
    }

    [Theory]
    [MemberData(nameof(PerItemFilters))]
    public void GivenTheDefaultLimits_WhenCompiledFiltersWalkManyItems_ThenEveryItemIsKept(string expression)
    {
        // Arrange
        var compiled = Compiler.TryCompile(new FhirPathParser().Parse(expression)).ShouldNotBeNull();

        // Act
        var result = compiled(PatientWithTwoHundredGivenNames, new EvaluationContext()).ToList();

        // Assert
        result.Count.ShouldBe(200);
    }

    [Fact]
    public void GivenOneContextReusedForManyCompiledEvaluations_WhenEachIsCheap_ThenNoneCarriesAnotherCallsCount()
    {
        // Arrange
        var context = new EvaluationContext();

        // Act & Assert: together the calls charge far more than one evaluation's budget, each alone very little.
        for (var call = 0; call < 10_000; call++)
        {
            Observation.Select(CompiledComparison, context).Count().ShouldBe(1);
        }
    }

    [Fact]
    public void GivenAContextWithALowStepLimit_WhenACompiledExpressionExceedsIt_ThenTheContextsLimitApplies()
    {
        // Arrange
        var context = new EvaluationContext { Limits = FhirPathEvaluationLimits.Default with { MaxSteps = 100 } };

        // Act & Assert
        Should.Throw<FhirPathResourceLimitExceededException>(() => Observation.Select(CompiledComparison, context).ToList());
    }

    [Fact]
    public void GivenALowStepLimit_WhenACompiledPathNavigatesMoreChildrenThanItAllows_ThenTheLimitApplies()
    {
        // Arrange: the interpreter charges a step per navigated child, so the compiled spelling must too.
        Compiler.TryCompile(new FhirPathParser().Parse(CompiledNavigation)).ShouldNotBeNull();
        var context = new EvaluationContext { Limits = FhirPathEvaluationLimits.Default with { MaxSteps = 100 } };

        // Act & Assert
        Should.Throw<FhirPathResourceLimitExceededException>(() => PatientWithManyGivenNames.Select(CompiledNavigation, context).ToList());
    }

    [Fact]
    public void GivenACompiledPathOverManyChildren_WhenCancelledMidEnumeration_ThenEnumerationStops()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        var results = PatientWithManyGivenNames.Select(CompiledNavigation, new EvaluationContext { CancellationToken = cancellation.Token });

        // Act
        cancellation.Cancel();

        // Assert
        Should.Throw<OperationCanceledException>(() => results.ToList());
    }

    [Fact]
    public void GivenOneContextSharedAcrossThreads_WhenEvaluatingCompiledExpressions_ThenEveryCallAnswers()
    {
        // Arrange
        var context = new EvaluationContext();

        // Act
        var counts = Enumerable.Range(0, 2_000)
            .AsParallel()
            .WithDegreeOfParallelism(8)
            .Select(_ => Observation.Select(CompiledComparison, context).Count())
            .ToList();

        // Assert
        counts.ShouldAllBe(count => count == 1);
    }

    [Fact]
    public void GivenAStepLimitBelowTheRootScopeCharge_WhenEvaluatingThis_ThenBothEnginesStop()
    {
        // Arrange - each engine binds its input to $this, charging ScopeSteps before the first node is evaluated.
        var ast = new FhirPathParser().Parse("$this");
        var compiled = Compiler.TryCompile(ast).ShouldNotBeNull();
        var context = new EvaluationContext { Limits = FhirPathEvaluationLimits.Default with { MaxSteps = EvaluationContext.ScopeSteps } };

        // Act & Assert
        Should.Throw<FhirPathResourceLimitExceededException>(() => compiled(Observation, context).ToList());
        Should.Throw<FhirPathResourceLimitExceededException>(() => new FhirPathEvaluator().Evaluate(Observation, ast, context).ToList());
        Should.Throw<FhirPathResourceLimitExceededException>(() => Observation.Select("$this", context).ToList());
    }

    [Fact]
    public void GivenAStepLimitCoveringTheRootScopeAndOneNode_WhenEvaluatingThis_ThenBothEnginesReturnTheInput()
    {
        // Arrange
        var ast = new FhirPathParser().Parse("$this");
        var compiled = Compiler.TryCompile(ast).ShouldNotBeNull();
        var context = new EvaluationContext { Limits = FhirPathEvaluationLimits.Default with { MaxSteps = EvaluationContext.ScopeSteps + 1 } };

        // Act
        var compiledResult = compiled(Observation, context).ToList();
        var interpretedResult = new FhirPathEvaluator().Evaluate(Observation, ast, context).ToList();

        // Assert
        compiledResult.ShouldBe([Observation]);
        interpretedResult.ShouldBe([Observation]);
    }

    [Fact]
    public void GivenAStringLimit_WhenCompiledOfTypeReturnsAnOversizedEngineString_ThenBothEnginesRefuseIt()
    {
        // Arrange
        var ast = new FhirPathParser().Parse("'abcd'.ofType(string)");
        var compiled = Compiler.TryCompile(ast).ShouldNotBeNull();
        var context = new EvaluationContext { Limits = FhirPathEvaluationLimits.Default with { MaxStringLength = 3 } };

        // Act & Assert
        Should.Throw<FhirPathResourceLimitExceededException>(() => compiled(Observation, context).ToList());
        Should.Throw<FhirPathResourceLimitExceededException>(() => new FhirPathEvaluator().Evaluate(Observation, ast, context).ToList());
        Should.Throw<FhirPathResourceLimitExceededException>(() => Observation.Select("'abcd'.ofType(string)", context).ToList());
    }

    [Fact]
    public void GivenAStringLimit_WhenCompiledOfTypeReturnsAnInBoundsEngineString_ThenBothEnginesReturnIt()
    {
        // Arrange
        var ast = new FhirPathParser().Parse("'abc'.ofType(string)");
        var compiled = Compiler.TryCompile(ast).ShouldNotBeNull();
        var context = new EvaluationContext { Limits = FhirPathEvaluationLimits.Default with { MaxStringLength = 3 } };

        // Act
        var compiledResult = compiled(Observation, context).Select(e => e.Value).ToList();
        var interpretedResult = new FhirPathEvaluator().Evaluate(Observation, ast, context).Select(e => e.Value).ToList();

        // Assert
        compiledResult.ShouldBe(["abc"]);
        interpretedResult.ShouldBe(["abc"]);
    }

    [Fact]
    public void GivenALowStepLimit_WhenCompiledOfTypeReadsALongResourceString_ThenBothEnginesStop()
    {
        // Arrange
        var ast = new FhirPathParser().Parse("code.text.ofType(string)");
        var compiled = Compiler.TryCompile(ast).ShouldNotBeNull();
        var context = new EvaluationContext { Limits = FhirPathEvaluationLimits.Default with { MaxSteps = 1_000 } };

        // Act & Assert
        Should.Throw<FhirPathResourceLimitExceededException>(() => compiled(ObservationWithLongTexts, context).ToList());
        Should.Throw<FhirPathResourceLimitExceededException>(() => new FhirPathEvaluator().Evaluate(ObservationWithLongTexts, ast, context).ToList());
    }

    [Fact]
    public void GivenAStringLimit_WhenCompiledFirstReturnsALongResourceString_ThenBothEnginesReturnIt()
    {
        // Arrange - resource strings are not subject to MaxStringLength, only engine-built strings are.
        var ast = new FhirPathParser().Parse("code.text.first()");
        var compiled = Compiler.TryCompile(ast).ShouldNotBeNull();
        var context = new EvaluationContext { Limits = FhirPathEvaluationLimits.Default with { MaxStringLength = 3 } };

        // Act
        var compiledResult = compiled(ObservationWithLongTexts, context).Select(e => e.Value).ToList();
        var interpretedResult = new FhirPathEvaluator().Evaluate(ObservationWithLongTexts, ast, context).Select(e => e.Value).ToList();

        // Assert
        compiledResult.Count.ShouldBe(1);
        compiledResult.ShouldBe(interpretedResult);
        compiledResult[0].ShouldBeOfType<string>().Length.ShouldBe(20_000);
    }

    [Fact]
    public void GivenALowStepLimit_WhenPlainNavigationReadsALongResourceString_ThenItSucceeds()
    {
        // Arrange
        var ast = new FhirPathParser().Parse("code.text");
        var compiled = Compiler.TryCompile(ast).ShouldNotBeNull();
        var context = new EvaluationContext { Limits = FhirPathEvaluationLimits.Default with { MaxSteps = 100 } };

        // Act
        var compiledResult = compiled(ObservationWithLongTexts, context).Select(e => e.Value).ToList();
        var interpretedResult = new FhirPathEvaluator().Evaluate(ObservationWithLongTexts, ast, context).Select(e => e.Value).ToList();

        // Assert
        compiledResult.ShouldBe(interpretedResult);
        compiledResult[0].ShouldBeOfType<string>().Length.ShouldBe(20_000);
    }

    [Theory]
    [InlineData("name.given.first()")]
    [InlineData("name.given.exists()")]
    public void GivenAShortItemFollowedByALongItem_WhenCompiledFunctionShortCircuits_ThenLaterTextIsNotCharged(string expression)
    {
        // Arrange - item 0 is short, item 1 is 20,000 chars (1,250 steps). A 100-step budget must succeed.
        var patient = ResourceJsonNode
            .Parse("{\"resourceType\":\"Patient\",\"id\":\"p\",\"name\":[{\"given\":[\"ok\",\"" + new string('a', 20_000) + "\"]}]}")
            .ToElement(FhirVersion.R4.GetSchemaProvider());
        var ast = new FhirPathParser().Parse(expression);
        var compiled = Compiler.TryCompile(ast).ShouldNotBeNull();
        var context = new EvaluationContext { Limits = FhirPathEvaluationLimits.Default with { MaxSteps = 100 } };

        // Act
        var compiledResult = compiled(patient, context).Select(e => e.Value).ToList();
        var interpretedResult = new FhirPathEvaluator().Evaluate(patient, ast, context).Select(e => e.Value).ToList();

        // Assert
        compiledResult.ShouldBe(interpretedResult);
    }
}
