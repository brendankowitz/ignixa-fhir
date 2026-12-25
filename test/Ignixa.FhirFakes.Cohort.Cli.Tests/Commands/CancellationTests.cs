// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

/// <summary>A cancelled command exits 1 and says what it left undone; it never looks like a success.</summary>
public sealed class CancellationTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public void Dispose()
    {
        _temp.Dispose();
        _output.Dispose();
        _error.Dispose();
    }

    [Fact]
    public async Task GivenRun_WhenCancelledAfterAPartCommits_ThenExitOneSayingTheShardIsIncomplete()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        Command run = RunCommand.Create(_ => null, location => new InterceptingSink(RunSinkFactory.Create(location)) { AfterCommit = _ => cancellation.Cancel() });

        // Act
        int exit = await InvokeAsync(run, cancellation.Token, "--patients", "3", "--density", "chart=0.1", "--out", Out);

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        _error.ToString().ShouldStartWith("Cancelled; shard 0 is incomplete");
        _output.ToString().ShouldBeEmpty();
        ManifestExists(Out, 0).ShouldBeFalse();
        File.Exists(FullPath(Out, RunLayout.ImportManifestFile)).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenRun_WhenCancelledWhileTheImportManifestIsWritten_ThenExitOneSayingTheShardIsComplete()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        Command run = RunCommand.Create(_ => null, location => new InterceptingSink(RunSinkFactory.Create(location))
        {
            BeforeBeginPart = path =>
            {
                if (path == RunLayout.ImportManifestFile)
                {
                    cancellation.Cancel();
                }
            },
        });

        // Act
        int exit = await InvokeAsync(run, cancellation.Token, "--patients", "1", "--density", "chart=0.1", "--out", Out);

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        _error.ToString().ShouldStartWith("Cancelled after shard 0 completed");
        ManifestExists(Out, 0).ShouldBeTrue();
        File.Exists(FullPath(Out, RunLayout.ImportManifestFile)).ShouldBeFalse();
    }

    [Theory]
    [InlineData("plan")]
    [InlineData("verify")]
    [InlineData("explain")]
    [InlineData("manifest merge")]
    public async Task GivenACommandOverACompleteRun_WhenCancelled_ThenExitOneSayingSoAndNothingWritten(string name)
    {
        // Arrange: each invocation succeeds, or for verify fails its checks after writing reports, when not cancelled.
        (await InvokeAsync(RunCommand.Create(_ => null), CancellationToken.None, "--patients", "1", "--shard", "0/1", "--density", "chart=0.1", "--out", Out))
            .ShouldBe(ExitCodes.Ok, _error.ToString());
        _output.GetStringBuilder().Clear();
        string patientId = Engine.CohortEngine.PatientId(Seed, 0);
        (Command command, string[] args) = name switch
        {
            "plan" => (PlanCommand.Create(), new[] { "--patients", "1", "--calibration-patients", "1", "--out", Path.Combine(Out, "new-plan.json") }),
            "verify" => (VerifyCommand.Create(), ["--sample", Out, "--density", "chart=0.1"]),
            "explain" => (ExplainCommand.Create(), ["--run", Out, "--id", patientId]),
            _ => (ManifestCommand.Create(), ["merge", "--run", Out]),
        };
        SortedDictionary<string, string> before = Checksums(Out);

        // Act
        int exit = await InvokeAsync(command, new CancellationToken(canceled: true), args);

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        _error.ToString().ShouldStartWith($"{name} was cancelled");
        _output.ToString().ShouldBeEmpty();
        Checksums(Out).ShouldBe(before);
    }

    private string Out => _temp.Sub("out");

    private Task<int> InvokeAsync(Command command, CancellationToken cancellationToken, params string[] args) =>
        command.Parse(args).InvokeAsync(new InvocationConfiguration { Output = _output, Error = _error }, cancellationToken);
}
