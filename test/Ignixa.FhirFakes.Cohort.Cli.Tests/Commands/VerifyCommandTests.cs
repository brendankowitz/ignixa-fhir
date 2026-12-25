// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

/// <summary>
/// <c>verify</c> over runs the <c>run</c> command generates: a clean run of the default model at reduced densities, the
/// same run with <c>volumes.lab.density=2</c>, and a tiny run for the cheap failure cases. The runs and their reports are
/// made once for the class (<see cref="Runs"/>).
/// </summary>
public sealed class VerifyCommandTests(VerifyCommandTests.Runs runs) : IClassFixture<VerifyCommandTests.Runs>, IDisposable
{
    // The model every run here follows, as flags both run and verify take.
    private static readonly string[] ModelFlags = ["--density", "chart=0.05", "--density", "medication=0.5", "--density", "icuMedication=0.5"];

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void GivenCleanRun_WhenVerifiedAgainstItsModel_ThenExitZeroWithAOneLineSummaryAndNoFailure()
    {
        // Act
        VerifyResult result = runs.Clean;

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        result.Output.TrimEnd().Split('\n').Length.ShouldBe(1);
        result.Output.ShouldStartWith("Verification passed: 0 failed");
        result.Error.ShouldBeEmpty();
        JsonNode report = result.Json;
        ((bool)report["passed"]!).ShouldBeTrue();
        Checks(report).Where(check => (string)check["status"]! == "fail").ShouldBeEmpty();
    }

    [Fact]
    public void GivenCleanRun_WhenVerified_ThenTheReportsAreWrittenUnderTheSampleByDefault()
    {
        // Act
        VerifyResult result = runs.Clean;

        // Assert
        result.ReportDirectory.ShouldBe(Path.Combine(runs.CleanRun, "_verify"));
        File.Exists(Path.Combine(result.ReportDirectory, "verify.json")).ShouldBeTrue();
        File.Exists(Path.Combine(result.ReportDirectory, "verify.md")).ShouldBeTrue();
        Directory.GetFiles(result.ReportDirectory).ShouldAllBe(path => !path.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public void GivenCleanRun_WhenVerified_ThenSampledR4ValidationFindsNoErrorInAnyKind()
    {
        // Act
        JsonObject[] r4 = [.. Checks(runs.Clean.Json).Where(check => (string)check["name"]! == "r4Errors")];

        // Assert: one check per kind directory with records, each validating some resources and finding no error.
        r4.Length.ShouldBe(Directory.GetDirectories(runs.CleanRun, "*", SearchOption.AllDirectories).Count(directory => Directory.EnumerateFiles(directory, "*.ndjson").Any()));
        r4.ShouldAllBe(check => (string)check["status"]! == "pass" && (double)check["measured"]! == 0);
        r4.ShouldAllBe(check => ((string)check["note"]!).Contains("validated", StringComparison.Ordinal));
    }

    [Fact]
    public void GivenCleanRun_WhenVerified_ThenTheIntegrityCensusResolvesEveryReferenceOnEveryPath()
    {
        // Act
        JsonObject[] census = [.. Checks(runs.Clean.Json).Where(check => (string)check["name"]! == "unresolvedReferences")];

        // Assert
        census.Length.ShouldBeGreaterThan(20);
        census.ShouldAllBe(check => (double)check["measured"]! == 0 && (string)check["status"]! == "pass");
        census.ShouldContain(check => (string)check["path"]! == "Observation.specimen");
    }

    [Fact]
    public void GivenCleanRun_WhenVerified_ThenTheClosedCatalogueCheckFindsOnlyCataloguedKinds()
    {
        // Act
        JsonObject check = Checks(runs.Clean.Json).Single(check => (string)check["name"]! == "unclassifiedRecords");

        // Assert
        ((string)check["status"]!).ShouldBe("pass");
        ((double)check["measured"]!).ShouldBe(0);
    }

    [Fact]
    public void GivenRunWithLabDensityDoubled_WhenVerifiedAgainstTheModel_ThenExitOneAndOnlyTheLabVolumeChecksFail()
    {
        // Act
        VerifyResult result = runs.DoubledLabs;

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Output.ShouldStartWith("Verification FAILED: 3 failed");
        string[] failed = [.. Checks(result.Json).Where(check => (string)check["status"]! == "fail").Select(check => (string)check["path"]!)];
        failed.ShouldBe(["$.volumes.lab.counts.long", "$.volumes.lab.counts.medium", "$.volumes.lab.counts.short"]);
        foreach (string path in failed)
        {
            result.Error.ShouldContain($"fail counts {path}: measured ");
        }
    }

    [Theory]
    [InlineData("Condition", "\"I10\"", "fail distinctPickWeights $.items.diagnosis; the model draws I10 ")]
    [InlineData("icu-chart", "\"8867-4\"", "fail quantiles $.items.chart.8867-4.values; the model shows it in about ")]
    public async Task GivenARunWithEveryLineOfACommonCodeStripped_WhenVerified_ThenItFailsNamingTheCode(string directory, string code, string failure)
    {
        // Arrange
        string sample = _temp.Sub("stripped");
        CopyDirectory(runs.CleanRun, sample);
        Directory.Delete(Path.Combine(sample, "_verify"), recursive: true);
        int stripped = 0;
        foreach (string file in Directory.EnumerateFiles(sample, "*.ndjson", SearchOption.AllDirectories).Where(file => file.Contains(directory, StringComparison.Ordinal)))
        {
            string[] lines = await File.ReadAllLinesAsync(file);
            string[] kept = [.. lines.Where(line => !line.Contains(code, StringComparison.Ordinal))];
            stripped += lines.Length - kept.Length;
            await File.WriteAllLinesAsync(file, kept);
        }

        stripped.ShouldBeGreaterThan(100);

        // Act
        VerifyResult result = await runs.VerifyAsync(sample, _temp.Sub("report"));

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Output.ShouldStartWith("Verification FAILED: 1 failed");
        result.Error.ShouldContain(failure);
    }

    [Fact]
    public async Task GivenARunWithEveryOrderOfACommonDrugMadeAnother_WhenVerified_ThenItFailsNamingTheDrug()
    {
        // Arrange: acetaminophen becomes sodium chloride wherever a drug is ordered or given, so no count changes.
        string sample = _temp.Sub("substituted");
        CopyDirectory(runs.CleanRun, sample);
        Directory.Delete(Path.Combine(sample, "_verify"), recursive: true);
        string[] files = [.. Directory.EnumerateFiles(sample, "*.ndjson", SearchOption.AllDirectories)];
        JsonNode[] medications = [.. files.SelectMany(File.ReadLines).Where(line => IsOfType(line, "Medication")).Select(line => JsonNode.Parse(line)!)];
        (string Old, string New)[] references = [.. IdsOf("161").Zip(IdsOf("9863"), (from, to) => ($"\"Medication/{from}\"", $"\"Medication/{to}\""))];
        references.ShouldNotBeEmpty();
        int substituted = 0;
        foreach (string file in files)
        {
            string[] lines = await File.ReadAllLinesAsync(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (IsOfType(lines[i], "MedicationRequest") || IsOfType(lines[i], "MedicationDispense") || IsOfType(lines[i], "MedicationAdministration"))
                {
                    string line = references.Aggregate(
                        lines[i].Replace("\"code\":\"161\"", "\"code\":\"9863\"", StringComparison.Ordinal),
                        (text, reference) => text.Replace(reference.Old, reference.New, StringComparison.Ordinal));
                    substituted += line == lines[i] ? 0 : 1;
                    lines[i] = line;
                }
            }

            await File.WriteAllLinesAsync(file, lines);
        }

        substituted.ShouldBeGreaterThan(100);

        // Act
        VerifyResult result = await runs.VerifyAsync(sample, _temp.Sub("report"));

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Output.ShouldStartWith("Verification FAILED: 1 failed");
        result.Error.ShouldContain("fail weights $.items.drug; the model draws 161 ");

        string[] IdsOf(string code) =>
            [.. medications.Where(medication => (string?)medication["code"]?["coding"]?[0]?["code"] == code).Select(medication => (string)medication["id"]!)];

        static bool IsOfType(string line, string type) => line.StartsWith($"{{\"resourceType\":\"{type}\",", StringComparison.Ordinal);
    }

    [Fact]
    public async Task GivenARunItsCapCuts_WhenVerifiedAgainstTheSameModel_ThenExitZero()
    {
        // Arrange
        string sample = _temp.Sub("capped");
        string[] cap = ["--set", "volumes.maxResourcesPerPatient=3000"];
        await Runs.GenerateAsync(sample, "150", cap);

        // Act
        VerifyResult result = await runs.VerifyAsync(sample, _temp.Sub("report"), cap);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        Checks(result.Json).ShouldContain(check => (string?)check["note"] == "skipped: volumes.maxResourcesPerPatient cuts it");
    }

    [Fact]
    public void GivenRunWithLabDensityDoubled_WhenVerifiedWithAReportDirectory_ThenTheReportsAreWrittenThere()
    {
        // Act
        VerifyResult result = runs.DoubledLabs;

        // Assert
        result.ReportDirectory.ShouldBe(runs.DoubledReport);
        File.Exists(Path.Combine(runs.DoubledReport, "verify.json")).ShouldBeTrue();
        Directory.Exists(Path.Combine(runs.DoubledRun, "_verify")).ShouldBeFalse();
    }

    [Fact]
    public void GivenAFailingRun_WhenItsMarkdownReportIsRead_ThenItListsEveryCheckWithItsStatus()
    {
        // Act
        VerifyResult result = runs.DoubledLabs;

        // Assert
        result.Markdown.ShouldContain("Result: **FAIL**");
        foreach (JsonObject check in Checks(result.Json))
        {
            string status = (string)check["status"]! == "fail" ? "FAIL" : (string)check["status"]!;
            result.Markdown.ShouldContain($"| {status} | {(string)check["name"]!} | `{(string)check["path"]!}` |");
        }
    }

    [Fact]
    public async Task GivenTheSameRun_WhenVerifiedTwice_ThenTheReportsAreByteIdentical()
    {
        // Act
        VerifyResult again = await runs.VerifyAsync(runs.CleanRun, _temp.Sub("again"));

        // Assert
        again.Exit.ShouldBe(ExitCodes.Ok, again.Error);
        ReadBytes(again.ReportDirectory, "verify.json").ShouldBe(ReadBytes(runs.Clean.ReportDirectory, "verify.json"));
        ReadBytes(again.ReportDirectory, "verify.md").ShouldBe(ReadBytes(runs.Clean.ReportDirectory, "verify.md"));
    }

    [Fact]
    public async Task GivenAKindMapRecognizingNothing_WhenVerified_ThenTheClosedCatalogueCheckFails()
    {
        // Arrange
        string kinds = _temp.Sub("kinds.json");
        Directory.CreateDirectory(_temp.Path);
        await File.WriteAllTextAsync(kinds, "{}");

        // Act
        VerifyResult result = await runs.VerifyAsync(runs.TinyRun, _temp.Sub("report"), "--kinds", kinds);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Error.ShouldContain("fail unclassifiedRecords $.support.unresolvedRecords");
    }

    [Fact]
    public async Task GivenAnUnknownThresholdKind_WhenVerified_ThenExitOneNamingItsPathAndNoReport()
    {
        // Act
        VerifyResult result = await runs.VerifyAsync(runs.TinyRun, _temp.Sub("report"), "--set", "support.verification.kz=0.2");

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Error.ShouldContain("$.support.verification.kz");
        Directory.Exists(_temp.Sub("report")).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAThresholdSetOnTheCommandLine_WhenVerified_ThenTheReportUsesIt()
    {
        // Act
        VerifyResult result = await runs.VerifyAsync(runs.TinyRun, _temp.Sub("report"), "--set", "support.verification.quantiles=0.5");

        // Assert
        ((double)result.Json["thresholds"]!["quantiles"]!).ShouldBe(0.5);
    }

    [Fact]
    public async Task GivenASampleFile_WhenVerifiedWithoutAReportDirectory_ThenTheReportsGoBesideItAndTheExitFollowsTheChecks()
    {
        // Arrange: the tiny run as one zip archive.
        string zip = _temp.Sub("tiny.zip");
        Directory.CreateDirectory(_temp.Path);
        await ZipFile.CreateFromDirectoryAsync(runs.TinyRun, zip, CancellationToken.None);

        // Act
        VerifyResult result = await runs.VerifyAsync(zip, reportDirectory: null, VerifyCommand.AllowUnmeasuredFlag);

        // Assert
        result.ReportDirectory.ShouldBe(zip + ".verify");
        File.Exists(Path.Combine(result.ReportDirectory, "verify.md")).ShouldBeTrue();
        result.Exit.ShouldBe((bool)result.Json["passed"]! ? ExitCodes.Ok : ExitCodes.Error, result.Error);
        ((long)result.Json["sample"]!["records"]!).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task GivenARecordOfATypeR4DoesNotDefine_WhenVerified_ThenItIsOneQuotedR4ErrorAndTheReportFailsWithoutAStackTrace()
    {
        // Arrange: the tiny run plus one record of an unknown type in a kind directory of its own.
        string sample = _temp.Sub("unknown-type");
        CopyDirectory(runs.TinyRun, sample);
        Directory.CreateDirectory(Path.Combine(sample, "Foo", "foo"));
        await File.WriteAllTextAsync(Path.Combine(sample, "Foo", "foo", "s0000-p0000.ndjson"), "{\"resourceType\":\"Foo\",\"id\":\"x\"}\n");

        // Act
        VerifyResult result = await runs.VerifyAsync(sample, _temp.Sub("report"));

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        JsonObject r4 = Checks(result.Json).Single(check => (string)check["name"]! == "r4Errors" && (string)check["path"]! == "Foo/foo");
        ((string)r4["status"]!).ShouldBe("fail");
        ((double)r4["measured"]!).ShouldBe(1);
        ((string)r4["note"]!).ShouldContain("Foo/foo/s0000-p0000.ndjson:1: no R4 StructureDefinition for 'Foo'");
        result.Error.ShouldContain("fail unclassifiedRecords");
        result.Error.ShouldNotContain(_temp.Path);
        result.Error.ShouldNotContain("   at ");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    public async Task GivenASampleWithoutRecords_WhenVerified_ThenExitOne(string sample)
    {
        // Arrange
        string path = _temp.Sub(sample);
        if (sample == "empty")
        {
            Directory.CreateDirectory(path);
        }

        // Act
        VerifyResult result = await runs.VerifyAsync(path, _temp.Sub("report"));

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Error.ShouldNotBeEmpty();
        Directory.Exists(_temp.Sub("report")).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenRunWithAFaultLedger_WhenVerified_ThenTheLedgerIsIgnored()
    {
        // Arrange: one run verified with its ledger, then again without it.
        string sample = _temp.Sub("ledger");
        await Runs.GenerateAsync(sample, "3", "--ledger");
        Directory.EnumerateFiles(Path.Combine(sample, "_ledger")).ShouldNotBeEmpty();
        VerifyResult withLedger = await runs.VerifyAsync(sample, _temp.Sub("with"));
        Directory.Delete(Path.Combine(sample, "_ledger"), recursive: true);

        // Act
        VerifyResult withoutLedger = await runs.VerifyAsync(sample, _temp.Sub("without"));

        // Assert
        withLedger.Exit.ShouldBe(withoutLedger.Exit, withLedger.Error);
        ReadBytes(withLedger.ReportDirectory, VerifyCommand.JsonReport).ShouldBe(ReadBytes(withoutLedger.ReportDirectory, VerifyCommand.JsonReport));
    }

    [Fact]
    public async Task GivenASampleTooSmallForAnyStatisticalCheck_WhenVerified_ThenExitOneSayingSoWithTheReportsWritten()
    {
        // Act
        VerifyResult result = await runs.VerifyAsync(runs.TinyRun, _temp.Sub("report"));

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Error.ShouldContain("no statistical check could be measured: the sample is too small for --min-patients-per-cell 10");
        result.Error.ShouldContain(VerifyCommand.AllowUnmeasuredFlag);
        Checks(result.Json).Where(IsStatistical).ShouldAllBe(check => check["measured"] == null);
    }

    [Fact]
    public async Task GivenASampleTooSmallForAnyStatisticalCheck_WhenVerified_ThenNeitherTheReportsNorTheSummaryLineSayPassed()
    {
        // Act: the tiny run draws no microbiology, which three patients can do, so no check fails.
        VerifyResult result = await runs.VerifyAsync(runs.TinyRun, _temp.Sub("report"));

        // Assert: the verdict the exit code gives is the one the reports and standard output give.
        result.Exit.ShouldBe(ExitCodes.Error);
        Checks(result.Json).Where(check => (string)check["status"]! == "fail").Select(check => $"{check["name"]} {check["path"]} {check["note"]}").ShouldBeEmpty();
        ((bool)result.Json["passed"]!).ShouldBeFalse();
        result.Json["summary"]!["statistical"]!["measured"]!.GetValue<int>().ShouldBe(0);
        result.Output.ShouldStartWith("Verification FAILED (no statistical check measured):");
        (await File.ReadAllTextAsync(Path.Combine(result.ReportDirectory, VerifyCommand.MarkdownReport))).ShouldContain("Result: **FAIL**");
    }

    [Fact]
    public async Task GivenASampleTooSmallForAnyStatisticalCheck_WhenVerifiedAllowingIt_ThenTheExitFollowsTheChecksWithAWarning()
    {
        // Act
        VerifyResult result = await runs.VerifyAsync(runs.TinyRun, _temp.Sub("report"), VerifyCommand.AllowUnmeasuredFlag);

        // Assert
        result.Exit.ShouldBe((bool)result.Json["passed"]! ? ExitCodes.Ok : ExitCodes.Error, result.Error);
        result.Error.ShouldContain("Warning: no statistical check could be measured");
        result.Error.ShouldContain($"Accepted with {VerifyCommand.AllowUnmeasuredFlag}");
    }

    [Fact]
    public void GivenCleanRun_WhenVerified_ThenMostStatisticalChecksAreMeasuredAndNoCoverageWarningIsPrinted()
    {
        // Act
        JsonObject[] statistical = [.. Checks(runs.Clean.Json).Where(IsStatistical)];

        // Assert
        statistical.Count(check => check["measured"] is not null).ShouldBeGreaterThan(statistical.Length / 2);
        runs.Clean.Error.ShouldNotContain("statistical check");
    }

    [Fact]
    public async Task GivenASampleMeasuringFewerThanHalfTheStatisticalChecks_WhenVerified_ThenStandardErrorSaysHowMany()
    {
        // Arrange: 12 patients clear --min-patients-per-cell 10 for only a few cells.
        string sample = _temp.Sub("thin");
        await Runs.GenerateAsync(sample, "12");

        // Act
        VerifyResult result = await runs.VerifyAsync(sample, _temp.Sub("report"));

        // Assert
        JsonObject[] statistical = [.. Checks(result.Json).Where(IsStatistical)];
        int measured = statistical.Count(check => check["measured"] is not null);
        measured.ShouldBeInRange(1, (statistical.Length - 1) / 2);
        result.Error.ShouldContain($"measured {measured} of {statistical.Length} statistical checks");
        result.Error.ShouldNotContain("no statistical check could be measured");
    }

    [Fact]
    public async Task GivenVerify_WhenInvoked_ThenControlReturnsBeforeItsWorkIsDoneSoCtrlCIsHandled()
    {
        // Arrange: a missing sample, so nothing is read that could hand control back by chance.
        using var error = new CallerReturnedWriter();

        // Act
        Task<int> verify = VerifyCommand.Create()
            .Parse(["--sample", _temp.Sub("missing")])
            .InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = error });
        error.CallerReturned();

        // Assert
        (await verify).ShouldBe(ExitCodes.Error);
        error.WroteAfterReturn.ShouldBe(true);
    }

    private static bool IsStatistical(JsonObject check) =>
        (string)check["name"]! is "quantiles" or "counts" or "shares" or "weights" or "distinctPickWeights" or "correlation" or "baselines" or "faultRates";

    private static byte[] ReadBytes(string directory, string name) => File.ReadAllBytes(Path.Combine(directory, name));

    private static void CopyDirectory(string source, string destination)
    {
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static JsonObject[] Checks(JsonNode report) => [.. report["checks"]!.AsArray().Select(check => check!.AsObject())];

    /// <summary>The runs and their verification results, made once for the class.</summary>
    public sealed class Runs : IAsyncLifetime, IDisposable
    {
        private const string Patients = "150";

        private readonly TempDirectory _temp = new();

        public string CleanRun => _temp.Sub("clean");

        public string DoubledRun => _temp.Sub("doubled");

        public string DoubledReport => _temp.Sub("doubled-report");

        public string TinyRun => _temp.Sub("tiny");

        public VerifyResult Clean { get; private set; } = null!;

        public VerifyResult DoubledLabs { get; private set; } = null!;

        public async Task InitializeAsync()
        {
            await GenerateAsync(CleanRun, Patients);
            await GenerateAsync(DoubledRun, Patients, "--set", "volumes.lab.density=2");
            await GenerateAsync(TinyRun, "3");
            Clean = await VerifyAsync(CleanRun, reportDirectory: null);
            DoubledLabs = await VerifyAsync(DoubledRun, DoubledReport);
        }

        public Task DisposeAsync() => Task.CompletedTask;

        public void Dispose() => _temp.Dispose();

        /// <summary>Runs <c>verify</c> of <paramref name="sample"/> against the run model, writing to <paramref name="reportDirectory"/>.</summary>
        public async Task<VerifyResult> VerifyAsync(string sample, string? reportDirectory, params string[] extra)
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            string[] args = ["--sample", sample, .. ModelFlags, .. reportDirectory is null ? Array.Empty<string>() : ["--report", reportDirectory], .. extra];
            int exit = await VerifyCommand.Create().Parse(args).InvokeAsync(new InvocationConfiguration { Output = stdout, Error = stderr });
            return new VerifyResult(exit, stdout.ToString(), stderr.ToString(), reportDirectory ?? VerifyCommand.DefaultReportDirectoryOf(sample));
        }

        /// <summary>Runs <c>run</c> of <paramref name="patients"/> patients of the run model into <paramref name="run"/>.</summary>
        public static async Task GenerateAsync(string run, string patients, params string[] extra)
        {
            using var stderr = new StringWriter();
            string[] args = ["--patients", patients, "--seed", "42", "--out", run, .. ModelFlags, .. extra];
            int exit = await RunCommand.Create(_ => null).Parse(args).InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = stderr });
            if (exit != ExitCodes.Ok)
            {
                throw new InvalidOperationException($"run exited {exit}: {stderr}");
            }
        }
    }

    /// <summary>A <c>verify</c> invocation's exit code, output and reports.</summary>
    public sealed record VerifyResult(int Exit, string Output, string Error, string ReportDirectory)
    {
        public JsonNode Json => JsonNode.Parse(File.ReadAllText(Path.Combine(ReportDirectory, "verify.json")))!;

        public string Markdown => File.ReadAllText(Path.Combine(ReportDirectory, "verify.md"));
    }
}
