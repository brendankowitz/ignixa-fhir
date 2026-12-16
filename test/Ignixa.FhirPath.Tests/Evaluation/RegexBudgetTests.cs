// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics;
using System.Text.RegularExpressions;
using Ignixa.Abstractions;
using Ignixa.FhirPath.Evaluation;
using Ignixa.FhirPath.Evaluation.Functions;
using Ignixa.FhirPath.Parser;
using Shouldly;

namespace Ignixa.FhirPath.Tests.Evaluation;

/// <summary>
/// Regex work belongs to the evaluation's budget: a pattern's length is bounded before it is built, and the time
/// matching takes is bounded by the steps the evaluation has left, not only per call.
/// </summary>
public class RegexBudgetTests
{
    private readonly FhirPathParser _parser = new();
    private readonly FhirPathEvaluator _evaluator = new();

    [Theory]
    [InlineData("matches")]
    [InlineData("matchesFull")]
    [InlineData("replaceMatches")]
    public void GivenAPatternLongerThanTheLimit_WhenUsed_ThenTheResourceLimitIsExceeded(string function)
    {
        // Arrange
        var pattern = new string('a', FhirPathRegex.MaxPatternLength + 1);
        var context = new EvaluationContext().WithEnvironmentVariable("p", FunctionHelpers.CreateString(pattern));
        var call = function == "replaceMatches" ? "replaceMatches(%p, 'x')" : function + "(%p)";

        // Act
        var exception = Should.Throw<FhirPathResourceLimitExceededException>(() => Evaluate("'b'." + call, context).ToList());

        // Assert
        exception.Message.ShouldContain($"{function}()");
    }

    [Fact]
    public void GivenAPatternAtTheLimit_WhenMatched_ThenItAnswers()
    {
        // Arrange
        var pattern = new string('a', FhirPathRegex.MaxPatternLength);
        var context = new EvaluationContext().WithEnvironmentVariable("p", FunctionHelpers.CreateString(pattern));

        // Act
        var result = Evaluate("'b'.matches(%p)", context).ToList();

        // Assert
        result.Single().Value.ShouldBe(false);
    }

    [Fact]
    public void GivenFewStepsLeft_WhenAMatchWouldRunToThePerCallTimeout_ThenItStopsWhenTheBudgetsTimeIsSpent()
    {
        // Arrange: 400,000 steps stand for 100 ms, so the match gets a fraction of its one-second per-call timeout.
        // The lookahead forces the backtracking engine, and (a+)+ inside it never finishes on this input.
        var context = new EvaluationContext
        {
            Limits = FhirPathEvaluationLimits.Default with { MaxSteps = 400_000 },
        }.WithEnvironmentVariable("s", FunctionHelpers.CreateString(new string('a', 40)));
        var stopwatch = Stopwatch.StartNew();

        // Act
        Should.Throw<FhirPathResourceLimitExceededException>(() => Evaluate("%s.matches('^(?=(a+)+b)')", context).ToList());

        // Assert
        stopwatch.Elapsed.ShouldBeLessThan(TimeSpan.FromMilliseconds(600));
    }

    [Fact]
    public void GivenAMatchThatTakesTime_WhenMatched_ThenItsElapsedTimeIsCharged()
    {
        // Arrange
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None);
        var regex = FhirPathRegex.Get("ab", System.Text.RegularExpressions.RegexOptions.None, "matches", budget);
        var input = new string('b', 1_000_000);
        var before = budget.StepsTaken;
        var stopwatch = Stopwatch.StartNew();

        // Act
        FhirPathRegex.IsMatch(regex, "ab", input, "matches", budget);
        stopwatch.Stop();

        // Assert - the outer stopwatch can include pauses outside the charged window, so it bounds the charge only from
        // above. Scanning a million characters takes far longer than 100 steps (25 microseconds) on any machine, while
        // an uncharged match would cost a single step.
        var charged = budget.StepsTaken - before;
        charged.ShouldBeGreaterThan(100);
        charged.ShouldBeLessThanOrEqualTo((long)(stopwatch.Elapsed.TotalNanoseconds / EvaluationBudget.NanosecondsPerStep) + 1);
    }

    [Fact]
    public void GivenNoTimeLimit_WhenARegexIsBuilt_ThenItGetsTheFullMatchTimeout()
    {
        // Arrange
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None);

        // Act
        var regex = FhirPathRegex.Get("no-time-limit", RegexOptions.None, "matches", budget);

        // Assert
        regex.MatchTimeout.ShouldBe(FhirPathRegex.MatchTimeout);
    }

    [Fact]
    public void GivenAShortTimeLimitAndAmpleSteps_WhenARegexIsBuilt_ThenItsMatchTimeoutFitsTheTimeLeft()
    {
        // Arrange
        var limit = TimeSpan.FromMilliseconds(100);
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default with { Timeout = limit }, CancellationToken.None);

        // Act
        var regex = FhirPathRegex.Get("short-time-limit", RegexOptions.None, "matches", budget);

        // Assert
        regex.MatchTimeout.ShouldBeLessThanOrEqualTo(limit);
    }

    [Fact]
    public void GivenLessTimeLeftThanTheSmallestFraction_WhenARegexIsBuilt_ThenItsMatchTimeoutIsWholeMillisecondsWithinIt()
    {
        // Arrange - the smallest fraction of the one-second cap is 15.6 ms, more than this evaluation has.
        var limit = TimeSpan.FromMilliseconds(12);
        FhirPathRegex.Get("warm-up", RegexOptions.None, "matches", new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None));
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default with { Timeout = limit }, CancellationToken.None);

        // Act
        var regex = FhirPathRegex.Get("almost-no-time-left", RegexOptions.None, "matches", budget);

        // Assert
        regex.MatchTimeout.ShouldBeLessThanOrEqualTo(limit);
        regex.MatchTimeout.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(1));
        (regex.MatchTimeout.Ticks % TimeSpan.TicksPerMillisecond).ShouldBe(0);
    }

    [Fact]
    public void GivenAnExpiredDeadline_WhenMatching_ThenItStopsBeforeTheCall()
    {
        // Arrange - the charge after a short match would not reach a check interval, so only a check before the call
        // can see the deadline.
        var regex = FhirPathRegex.Get("a", RegexOptions.None, "matches", new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None));
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default with { Timeout = TimeSpan.FromTicks(1) }, CancellationToken.None);
        Thread.Sleep(5);

        // Act & Assert
        Should.Throw<FhirPathResourceLimitExceededException>(() => FhirPathRegex.IsMatch(regex, "a", "a", "matches", budget))
            .Message.ShouldContain("time limit");
    }

    [Fact]
    public void GivenACancelledEvaluation_WhenReplacing_ThenTheCancellationPropagatesWithItsToken()
    {
        // Arrange - one step short of a check interval, with room for the step but not for the time the scan takes.
        using var cancellation = new CancellationTokenSource();
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default with { MaxSteps = EvaluationBudget.CheckInterval + 1 }, cancellation.Token);
        var regex = FhirPathRegex.Get("b", RegexOptions.None, "replaceMatches", new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None));
        budget.Charge(EvaluationBudget.CheckInterval - 1);
        cancellation.Cancel();

        // Act
        var exception = Should.Throw<OperationCanceledException>(
            () => FhirPathRegex.Replace(regex, "b", new string('a', 100_000) + "b", "c", "replaceMatches", budget));

        // Assert
        exception.CancellationToken.ShouldBe(cancellation.Token);
    }

    [Fact]
    public void GivenAMatchThatTimesOut_WhenItsTimeExceedsTheRemainingSteps_ThenTheTimeoutKeepsItsCause()
    {
        // Arrange - a one-millisecond match costs about 4,000 steps, far more than the 100 left; charging that from
        // the finally used to replace the timeout with a plain step-budget failure.
        var regex = new Regex("^(?=(a+)+b)", RegexOptions.None, TimeSpan.FromMilliseconds(1));
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default with { MaxSteps = 100 }, CancellationToken.None);

        // Act
        var exception = Should.Throw<FhirPathResourceLimitExceededException>(
            () => FhirPathRegex.IsMatch(regex, "^(?=(a+)+b)", new string('a', 40), "matches", budget));

        // Assert
        exception.InnerException.ShouldBeOfType<RegexMatchTimeoutException>();
        budget.StepsTaken.ShouldBeGreaterThan(100);
    }

    [Fact]
    public void GivenAnExhaustedBudget_WhenAMatchSucceeds_ThenItsElapsedChargeStillStopsTheEvaluation()
    {
        // Arrange
        var regex = FhirPathRegex.Get("a", RegexOptions.None, "matches", new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None));
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default with { MaxSteps = 10_000 }, CancellationToken.None);
        budget.Charge(budget.Limits.MaxSteps);

        // Act & Assert
        Should.Throw<FhirPathResourceLimitExceededException>(() => FhirPathRegex.IsMatch(regex, "a", "a", "matches", budget))
            .Message.ShouldContain("step budget");
    }

    [Fact]
    public void GivenRepeatedUnterminatedPlaceholdersFollowedByReferences_WhenParsed_ThenParsingStaysLinearAndPreservesReferences()
    {
        // Arrange
        var substitution = string.Concat(Enumerable.Repeat("${", 20_000)) + "$1$&$_";
        var stopwatch = Stopwatch.StartNew();

        // Act
        var parsed = RegexSubstitution.Parse(substitution);
        stopwatch.Stop();

        // Assert
        stopwatch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(1));
        parsed.LiteralLength.ShouldBe(40_002);
        parsed.GroupReferences.ShouldBe(1);
        parsed.MatchReferences.ShouldBe(1);
        parsed.InputReferences.ShouldBe(1);
        parsed.NeedsCaptures.ShouldBeTrue();
    }

    private IEnumerable<IElement> Evaluate(string expression, EvaluationContext context) =>
        _evaluator.Evaluate(FunctionHelpers.CreateInteger(0), _parser.Parse(expression), context);
}
