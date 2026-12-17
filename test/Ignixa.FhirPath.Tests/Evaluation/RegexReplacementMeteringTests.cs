// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics;
using System.Text.RegularExpressions;
using Ignixa.FhirPath.Evaluation;
using Ignixa.FhirPath.Evaluation.Functions;
using Shouldly;

namespace Ignixa.FhirPath.Tests.Evaluation;

/// <summary>
/// <c>replaceMatches()</c> walks its matches twice, to bound the result and to build it. Both walks stop between
/// matches to charge the time spent and to observe cancellation and the deadline, and the bound they refuse on only
/// grows.
/// </summary>
/// <remarks>
/// The tests that count scans are regressions: at the base commit a replacement charged one step a match, read the
/// clock and the token only after the first walk, and billed the time of both walks once the result existed, so each
/// of them finished the walk it was in - 11 scans, or all 22 - before it stopped. <see cref="ScriptedRegex"/> makes
/// the timing exact: it finds each <c>a</c> through the same <see cref="Regex"/> surface a compiled pattern uses,
/// and runs a script before each scan.
/// </remarks>
public class RegexReplacementMeteringTests
{
    private const string TenMatches = "aaaaaaaaaa";

    /// <summary>The first walk scans once a match and once more to find there are no others.</summary>
    private const int FirstScanOfTheSecondWalk = 12;

    /// <summary>A literal and a reference take different second walks; both are covered in each walk.</summary>
    public static TheoryData<string, int> SubstitutionsAndScans() => new()
    {
        { "x", 1 },
        { "x", FirstScanOfTheSecondWalk },
        { "<$0>", 1 },
        { "<$0>", FirstScanOfTheSecondWalk },
    };

    [Theory]
    [MemberData(nameof(SubstitutionsAndScans))]
    public void GivenAMatchThatTakesLongerThanTheStepsLeft_WhenReplacing_ThenNoFurtherMatchIsLookedFor(string substitution, int slowScan)
    {
        // Arrange - five milliseconds stand for 20,000 steps, twice the budget.
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default with { MaxSteps = 10_000 }, CancellationToken.None);
        var regex = new ScriptedRegex(scan =>
        {
            if (scan == slowScan)
            {
                Spend(TimeSpan.FromMilliseconds(5));
            }
        });

        // Act
        var exception = Should.Throw<FhirPathResourceLimitExceededException>(
            () => FhirPathRegex.Replace(regex, "a", TenMatches, substitution, "replaceMatches", budget));

        // Assert
        exception.Message.ShouldContain("step budget");
        regex.Scans.ShouldBeLessThanOrEqualTo(slowScan);
    }

    [Theory]
    [MemberData(nameof(SubstitutionsAndScans))]
    public void GivenCancellationDuringAMatch_WhenReplacing_ThenItStopsBeforeTheNextMatch(string substitution, int cancellingScan)
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default, cancellation.Token);
        var regex = new ScriptedRegex(scan =>
        {
            if (scan == cancellingScan)
            {
                cancellation.Cancel();
            }
        });

        // Act
        var exception = Should.Throw<OperationCanceledException>(
            () => FhirPathRegex.Replace(regex, "a", TenMatches, substitution, "replaceMatches", budget));

        // Assert
        exception.CancellationToken.ShouldBe(cancellation.Token);
        regex.Scans.ShouldBe(cancellingScan);
    }

    [Theory]
    [MemberData(nameof(SubstitutionsAndScans))]
    public void GivenTheDeadlinePassingDuringAMatch_WhenReplacing_ThenItStopsBeforeTheNextMatch(string substitution, int expiringScan)
    {
        // Arrange - the scan returns once the deadline has passed, however long that takes on this machine.
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default with { Timeout = TimeSpan.FromMilliseconds(100) }, CancellationToken.None);
        var regex = new ScriptedRegex(scan =>
        {
            if (scan == expiringScan)
            {
                SpinWait.SpinUntil(() => budget.RemainingTime == TimeSpan.Zero);
            }
        });

        // Act
        var exception = Should.Throw<FhirPathResourceLimitExceededException>(
            () => FhirPathRegex.Replace(regex, "a", TenMatches, substitution, "replaceMatches", budget));

        // Assert
        exception.Message.ShouldContain("time limit");
        regex.Scans.ShouldBeLessThanOrEqualTo(expiringScan);
    }

    [Theory]
    [MemberData(nameof(SubstitutionsAndScans))]
    public void GivenAMatchThatTimesOutAfterSpendingTheBudget_WhenReplacing_ThenTheTimeoutKeepsItsCause(string substitution, int scanBeforeTheTimeout)
    {
        // Arrange - the time is charged while the timeout is in flight, and must not replace it.
        // 200,000 steps = 50 ms of wall-clock headroom so CI runner pauses during scans 1..12 do not
        // exhaust the step budget before the scripted timeout scan runs.
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default with { MaxSteps = 200_000 }, CancellationToken.None);
        var regex = new ScriptedRegex(scan =>
        {
            if (scan == scanBeforeTheTimeout + 1)
            {
                Spend(TimeSpan.FromMilliseconds(60));
                throw new RegexMatchTimeoutException(TenMatches, "a", TimeSpan.FromMilliseconds(1));
            }
        });

        // Act
        var exception = Should.Throw<FhirPathResourceLimitExceededException>(
            () => FhirPathRegex.Replace(regex, "a", TenMatches, substitution, "replaceMatches", budget));

        // Assert
        exception.InnerException.ShouldBeOfType<RegexMatchTimeoutException>();
        budget.StepsTaken.ShouldBeGreaterThan(budget.Limits.MaxSteps);
    }

    [Theory]
    [InlineData("x")]
    [InlineData("<$0>")]
    public void GivenMatchesThatEachTakeTime_WhenReplaced_ThenTheTimeIsChargedOnce(string substitution)
    {
        // Arrange
        var perScan = TimeSpan.FromMilliseconds(1);
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None);
        var regex = new ScriptedRegex(_ => Spend(perScan));
        var stopwatch = Stopwatch.StartNew();

        // Act
        FhirPathRegex.Replace(regex, "a", TenMatches, substitution, "replaceMatches", budget);
        stopwatch.Stop();

        // Assert - every scan's time is charged, less at most the fraction of a step the last charge rounds away, and
        // the whole charge fits in the time the call took: an interval billed twice would exceed it. The allowance is
        // the counted work, a step a match and the result's length.
        var spentInScans = regex.Scans * perScan.TotalNanoseconds / EvaluationBudget.NanosecondsPerStep;
        var elapsed = stopwatch.Elapsed.TotalNanoseconds / EvaluationBudget.NanosecondsPerStep;
        regex.Scans.ShouldBe(2 * (TenMatches.Length + 1));
        ((double)budget.StepsTaken).ShouldBeGreaterThanOrEqualTo(spentInScans - 1);
        ((double)budget.StepsTaken).ShouldBeLessThanOrEqualTo(elapsed + TenMatches.Length + 8);
    }

    [Theory]
    [InlineData("b", "$$")]
    [InlineData("b", "$")]
    [InlineData("b", "$$$")]
    [InlineData("b", "a$")]
    [InlineData("b", "$x")]
    [InlineData("b", "${")]
    [InlineData("b", "${x")]
    [InlineData("b", "x$$y$$")]
    [InlineData("b", "")]
    [InlineData("x*", "-")]
    [InlineData("(b)(c)?", "$$1")]
    [InlineData("(b)(c)?", "$1")]
    [InlineData("(b)(c)?", "[$2]")]
    [InlineData("(b)(c)?", "${1}$$${2}")]
    [InlineData("(b)(c)?", "$0$&")]
    [InlineData("(b)(c)?", "$`|$'")]
    [InlineData("(b)(c)?", "$_")]
    [InlineData("(b)(c)?", "$+")]
    [InlineData("(b)(c)?", "$5")]
    [InlineData("(b)(c)?", "${missing}")]
    [InlineData("(?<first>b)(c)?", "${first}!")]
    [InlineData(@"(b)(?=c)", "<$1>")]
    [InlineData(@"(\w)\1", "$1$$")]
    [InlineData("b", "${$_$_}")]
    [InlineData("(b)", "${1$_}")]
    [InlineData("(b)", "${x$0}")]
    [InlineData("b", "${a$$b}")]
    public void GivenASubstitution_WhenReplaced_ThenTheResultIsWhatRegexReplaceProduces(string pattern, string substitution)
    {
        // Arrange
        const string Input = "abcab$bb aacc";
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None);
        var regex = FhirPathRegex.Get(pattern, RegexOptions.None, "replaceMatches", budget);

        // Act
        var replaced = FhirPathRegex.Replace(regex, pattern, Input, substitution, "replaceMatches", budget);

        // Assert
        replaced.ShouldBe(new Regex(pattern, RegexOptions.CultureInvariant).Replace(Input, substitution));
    }

    [Theory]
    [InlineData("b", "${$_$_}")]
    [InlineData("(b)", "${1$_}")]
    [InlineData("(b)", "${x$0}")]
    [InlineData("b", "${$_$_$_$_$_}")]
    public void GivenAMalformedBracedSubstitutionWithEmbeddedReferences_WhenParsed_ThenMaxExpansionLengthBoundsActualExpansion(string pattern, string substitution)
    {
        // Arrange
        const string Input = "abcab$bb aacc";
        var regex = new Regex(pattern, RegexOptions.CultureInvariant);
        var shape = RegexSubstitution.Parse(substitution);
        var match = regex.Match(Input);

        // Act
        var actual = match.Result(substitution);
        var bound = shape.MaxExpansionLength(match.Index, match.Length, Input.Length, match.Length);

        // Assert
        bound.ShouldBeGreaterThanOrEqualTo(actual.Length);
    }

    [Fact]
    public void GivenNoMatch_WhenReplaced_ThenTheInputIsReturned()
    {
        // Arrange
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None);
        var regex = FhirPathRegex.Get("z", RegexOptions.None, "replaceMatches", budget);

        // Act
        var replaced = FhirPathRegex.Replace(regex, "z", TenMatches, "x", "replaceMatches", budget);

        // Assert
        replaced.ShouldBeSameAs(TenMatches);
    }

    [Fact]
    public void GivenExpansionsWhoseSumDoesNotFitALong_WhenBounded_ThenTheBoundSaturatesAndIsRefused()
    {
        // Arrange - lengths only: nothing of this size is allocated.
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default with { MaxStringLength = int.MaxValue }, CancellationToken.None);
        var bound = default(ReplacementLengthBound);

        // Act
        bound.AddMatch(matchIndex: 3, matchLength: 2, maxExpansionLength: long.MaxValue - 10);
        var beforeTheBoundary = bound.Length;
        bound.AddMatch(matchIndex: 5, matchLength: 0, maxExpansionLength: 8);
        bound.AddTail(inputLength: int.MaxValue);

        // Assert - an unchecked sum would have wrapped to a negative length, which is under every limit.
        beforeTheBoundary.ShouldBe(long.MaxValue - 7);
        bound.Length.ShouldBe(long.MaxValue);
        Should.Throw<FhirPathResourceLimitExceededException>(() => budget.EnsureStringLength(bound.Length, "replaceMatches()"))
            .Message.ShouldContain("replaceMatches()");
    }

    [Fact]
    public void GivenMatchesAndTheTextBetweenThem_WhenBounded_ThenTheBoundCountsEachPartOnce()
    {
        // Arrange - "..mm...m...." replaced with at most five, then at most seven characters.
        var bound = default(ReplacementLengthBound);

        // Act
        bound.AddMatch(matchIndex: 2, matchLength: 2, maxExpansionLength: 5);
        bound.AddMatch(matchIndex: 7, matchLength: 1, maxExpansionLength: 7);
        bound.AddTail(inputLength: 12);

        // Assert
        bound.Length.ShouldBe(2 + 5 + 3 + 7 + 4);
    }

    [Fact]
    public void GivenAReplacementShorterThanItsMatches_WhenTheResultFitsTheLimit_ThenItIsBuilt()
    {
        // Arrange - the input is ten times the string limit; what is left of it is not.
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default with { MaxStringLength = 10 }, CancellationToken.None);
        var regex = FhirPathRegex.Get("a+", RegexOptions.None, "replaceMatches", budget);
        var input = new string('a', 50) + "b" + new string('a', 50);

        // Act
        var replaced = FhirPathRegex.Replace(regex, "a+", input, string.Empty, "replaceMatches", budget);

        // Assert
        replaced.ShouldBe("b");
    }

    [Fact]
    public void GivenALargeDoubledDollarSubstitutionWithNoMatch_WhenReplaced_ThenDecodedLiteralIsNotAllocated()
    {
        // Arrange - 200,000 "$$" pairs would decode to a 200,000-char (~400 KB) string if allocated eagerly.
        var substitution = new string('$', 400_000);
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None);
        var regex = FhirPathRegex.Get("z", RegexOptions.None, "replaceMatches", budget);

        // Warm up regex path.
        FhirPathRegex.NeedsCaptures("$$");
        FhirPathRegex.Replace(regex, "z", TenMatches, "$$", "replaceMatches", budget);

        // Act
        var before = GC.GetAllocatedBytesForCurrentThread();
        var needsCaptures = FhirPathRegex.NeedsCaptures(substitution);
        var replaced = FhirPathRegex.Replace(regex, "z", TenMatches, substitution, "replaceMatches", budget);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Assert
        needsCaptures.ShouldBeFalse();
        replaced.ShouldBeSameAs(TenMatches);
        allocated.ShouldBeLessThan(64 * 1024);
    }

    [Fact]
    public void GivenALargeDoubledDollarSubstitutionThatExceedsStringLimit_WhenMatched_ThenRefusedBeforeDecoding()
    {
        // Arrange
        var substitution = new string('$', 400_000);
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default with { MaxStringLength = 100 }, CancellationToken.None);
        var regex = FhirPathRegex.Get("a", RegexOptions.None, "replaceMatches", budget);

        // Warm up.
        FhirPathRegex.Replace(regex, "a", "a", "$$", "replaceMatches", new EvaluationBudget(FhirPathEvaluationLimits.Default, CancellationToken.None));

        // Act
        var before = GC.GetAllocatedBytesForCurrentThread();
        Should.Throw<FhirPathResourceLimitExceededException>(() =>
            FhirPathRegex.Replace(regex, "a", "a", substitution, "replaceMatches", budget));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Assert
        allocated.ShouldBeLessThan(64 * 1024);
    }

    [Fact]
    public void GivenAnExpandingReplacement_WhenTheBoundPassesTheLimit_ThenItIsRefusedAtThatMatch()
    {
        // Arrange - ten characters a match against a limit of 25: the third match is one too many.
        var budget = new EvaluationBudget(FhirPathEvaluationLimits.Default with { MaxStringLength = 25 }, CancellationToken.None);
        var regex = new ScriptedRegex(_ => { });

        // Act
        var exception = Should.Throw<FhirPathResourceLimitExceededException>(
            () => FhirPathRegex.Replace(regex, "a", TenMatches, "0123456789", "replaceMatches", budget));

        // Assert
        exception.Message.ShouldContain("replaceMatches()");
        regex.Scans.ShouldBe(3);
    }

    private static void Spend(TimeSpan time)
    {
        var start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start) < time)
        {
            Thread.SpinWait(20);
        }
    }

    /// <summary>
    /// A regex that matches each <c>a</c>, built the way a source-generated one is, whose runner calls a script with
    /// the scan's number before it looks for the next match.
    /// </summary>
    private sealed class ScriptedRegex : Regex
    {
        public ScriptedRegex(Action<int> beforeScan)
        {
            pattern = "a";
            roptions = RegexOptions.None;
            internalMatchTimeout = InfiniteMatchTimeout;
            capsize = 1;
            factory = new RunnerFactory(this, beforeScan);
        }

        /// <summary>The scans started so far, across every call.</summary>
        public int Scans { get; private set; }

        private sealed class RunnerFactory(ScriptedRegex owner, Action<int> beforeScan) : RegexRunnerFactory
        {
            protected override RegexRunner CreateInstance() => new Runner(owner, beforeScan);
        }

        private sealed class Runner(ScriptedRegex owner, Action<int> beforeScan) : RegexRunner
        {
            protected override void Scan(ReadOnlySpan<char> text)
            {
                beforeScan(++owner.Scans);

                var offset = text[runtextpos..].IndexOf('a');
                if (offset < 0)
                {
                    runtextpos = text.Length;
                    return;
                }

                var start = runtextpos + offset;
                runtextpos = start + 1;
                Capture(0, start, runtextpos);
            }
        }
    }
}
