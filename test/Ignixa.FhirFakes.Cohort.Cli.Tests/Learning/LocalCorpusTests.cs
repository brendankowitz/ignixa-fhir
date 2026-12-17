// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Shouldly;
using Xunit.Abstractions;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Learning;

/// <summary>
/// The learner against a corpus the user keeps locally, skipped unless <see cref="CorpusVariable"/> and
/// <see cref="KindsVariable"/> are set, so it never runs in CI and no corpus byte enters the repository. It drives the
/// commands a user would: <c>learn</c> the corpus, <c>run</c> 100 patients over the learned layer, and <c>verify</c> the
/// run against the learned model.
/// </summary>
/// <remarks>
/// Only counts are printed: the learn wall clock, the records and patients learned and the check outcomes. A failing
/// command's own messages are not, as they can name corpus files; rerun the command by hand to read them.
/// </remarks>
public sealed class LocalCorpusTests(ITestOutputHelper output) : IDisposable
{
    /// <summary>The corpus: a directory, a .zip archive, or a .ndjson or .ndjson.gz file.</summary>
    public const string CorpusVariable = "COHORT_LOCAL_CORPUS";

    /// <summary>The kind map JSON naming the corpus's kinds (<c>learn --kinds</c>).</summary>
    public const string KindsVariable = "COHORT_LOCAL_KINDS";

    private const string Patients = "100";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [SkippableFact]
    public async Task GivenALocalCorpus_WhenLearnedAndARunOfTheLearnedModelIsVerified_ThenVerificationPasses()
    {
        // Arrange
        string? corpus = Environment.GetEnvironmentVariable(CorpusVariable);
        string? kinds = Environment.GetEnvironmentVariable(KindsVariable);
        Skip.If(
            string.IsNullOrEmpty(corpus) || string.IsNullOrEmpty(kinds),
            $"Set {CorpusVariable} (a local corpus directory, .zip or .ndjson[.gz] file) and {KindsVariable} (its kind map JSON) to learn, run and verify against a local corpus.");
        string layer = _temp.Sub("learned-model.json");
        string run = _temp.Sub("run");

        // Act
        var stopwatch = Stopwatch.StartNew();
        int learned = await InvokeAsync(LearnCommand.Create(), ["--input", corpus!, "--kinds", kinds!, "--out", layer]);
        TimeSpan learning = stopwatch.Elapsed;
        learned.ShouldBe(ExitCodes.Ok, "learn failed; rerun ignixa-cohort learn with the same arguments to read why.");
        JsonNode support = JsonNode.Parse(await File.ReadAllBytesAsync(layer))!["support"]!;
        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"learn: {(long)support["records"]!} records of {(long)support["patients"]!} patients in {learning.TotalSeconds:0.0} s."));

        int generated = await InvokeAsync(RunCommand.Create(_ => null), ["--patients", Patients, "--out", run, "--model", layer]);
        generated.ShouldBe(ExitCodes.Ok, "run over the learned layer failed; rerun ignixa-cohort run --model <layer> to read why.");
        int verified = await InvokeAsync(VerifyCommand.Create(), ["--sample", run, "--model", layer]);

        // Assert
        JsonNode report = JsonNode.Parse(await File.ReadAllBytesAsync(Path.Combine(run, VerifyCommand.DefaultReportDirectory, VerifyCommand.JsonReport)))!;
        JsonNode summary = report["summary"]!;
        string failedKinds = string.Join(", ", report["checks"]!.AsArray()
            .Where(check => (string)check!["status"]! == "fail")
            .GroupBy(check => (string)check!["name"]!, StringComparer.Ordinal)
            .Select(kind => string.Create(CultureInfo.InvariantCulture, $"{kind.Key} {kind.Count()}")));
        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"verify: {(int)summary["checks"]!} checks, {(int)summary["passed"]!} passed, {(int)summary["failed"]!} failed ({failedKinds}), {(int)summary["skipped"]!} skipped."));
        verified.ShouldBe(ExitCodes.Ok, "verify failed; rerun ignixa-cohort run and verify with --model <layer> to read the failing checks.");
        ((int)summary["passed"]!).ShouldBeGreaterThan(0);
    }

    // Runs a command with its output discarded: messages may name corpus files.
    private static Task<int> InvokeAsync(Command command, string[] args) =>
        command.Parse(args).InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = TextWriter.Null });
}
