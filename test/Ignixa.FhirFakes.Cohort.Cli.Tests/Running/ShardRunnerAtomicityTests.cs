// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Cli.Running;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Running;

/// <summary>
/// Review Focus #4: a run stopped by a cap, cancelled or failing mid-shard never commits a partial line or a shard
/// manifest, and a rerun reproduces the clean run's checksums.
/// </summary>
public sealed class ShardRunnerAtomicityTests : IDisposable
{
    private const long Patients = 20;
    private const long PartSize = 100_000;

    // A cap the first two patients fit under and the third crosses, so parts roll before the cap stops the shard;
    // derived from the default model, whose patient sizes are its calibration's business.
    private static readonly Lazy<long> CapAfterTwoPatients = new(() => PerPatientNdjson(0, 2).Sum(patient => patient.Sum(kind => (long)kind.Length)) + 1);

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task GivenMaxBytesHit_WhenRun_ThenNoManifestAndOnlyWholeLines() =>
        (await RunWithMaxBytes(50_000)).ShouldSatisfyAllConditions(
            r => r.ManifestExists.ShouldBeFalse(),
            r => r.AllPartsEndWithNewline.ShouldBeTrue(),
            r => r.ExitCode.ShouldBe(ExitCodes.Refused)); // RF4

    [Fact]
    public async Task GivenMaxBytesHitAfterPartsRolled_WhenRun_ThenCommittedPartsAreWholeCleanRunParts()
    {
        // Arrange
        SortedDictionary<string, string> clean = await CleanRunChecksums();

        // Act
        CappedRun capped = await RunWithMaxBytes(CapAfterTwoPatients.Value);

        // Assert
        capped.ShouldSatisfyAllConditions(
            r => r.ExitCode.ShouldBe(ExitCodes.Refused),
            r => r.ManifestExists.ShouldBeFalse(),
            r => r.AllPartsEndWithNewline.ShouldBeTrue(),
            r => r.Checksums.ShouldNotBeEmpty("expected parts rolled and committed before the cap"),
            r => r.Checksums.ShouldAllBe(file => clean.ContainsKey(file.Key) && clean[file.Key] == file.Value));
    }

    [Fact]
    public async Task GivenMaxBytesStop_WhenRerunWithoutCap_ThenIdenticalChecksums()
    {
        // Arrange
        CappedRun capped = await RunWithMaxBytes(CapAfterTwoPatients.Value);

        // Act
        int exit = await RunAsync(capped.Root, Options(0, Patients, partSize: PartSize));

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        Checksums(capped.Root).ShouldBe(await CleanRunChecksums());
    }

    [Fact]
    public async Task GivenCancelledMidShard_WhenRerun_ThenIdenticalChecksums() =>
        (await CancelThenRerun()).ShouldBe(await CleanRunChecksums()); // RF4

    [Fact]
    public async Task GivenMaxPatientsAboveCap_WhenRun_ThenRefusedUpFrontNothingWritten() =>
        (await RunCli("run --patients 20000 --out {tmp}")).ShouldSatisfyAllConditions(
            r => r.Exit.ShouldBe(2),
            r => r.Files.ShouldBeEmpty());

    [Fact]
    public async Task GivenShardAboveMaxPatients_WhenRunnerRun_ThenRefusedBeforeTouchingTheSink()
    {
        // Arrange
        int sinkCalls = 0;
        var sink = new InterceptingSink(new LocalFileSink(_temp.Sub("refused"))) { BeforeBeginPart = _ => sinkCalls++ };

        // Act
        int exit = await RunAsync(sink, Options(0, 11, maxPatients: 10));

        // Assert
        exit.ShouldBe(ExitCodes.Refused);
        sinkCalls.ShouldBe(0);
        Files(_temp.Sub("refused")).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenSinkFailsMidShard_WhenRun_ThenFailurePropagatesWithoutManifestOrTempFiles()
    {
        // Arrange
        string root = _temp.Sub("failing");
        int begun = 0;
        var sink = new InterceptingSink(new LocalFileSink(root))
        {
            BeforeBeginPart = _ =>
            {
                if (++begun == 4)
                {
                    throw new IOException("disk full");
                }
            },
        };

        // Act
        IOException exception = await Should.ThrowAsync<IOException>(() => RunAsync(sink, Options(0, Patients, partSize: PartSize)));

        // Assert
        exception.Message.ShouldBe("disk full");
        ManifestExists(root, 0).ShouldBeFalse();
        Files(root).ShouldAllBe(path => !path.EndsWith(".tmp", StringComparison.Ordinal));
        AllPartsEndWithNewline(root).ShouldBeTrue();
    }

    [Fact]
    public async Task GivenForcedRerunCancelled_WhenInspected_ThenPreviousManifestIsGone()
    {
        // Arrange
        string root = _temp.Sub("force-cancel");
        (await RunAsync(root, Options(0, Patients, partSize: PartSize))).ShouldBe(ExitCodes.Ok);
        using var cts = new CancellationTokenSource();
        var sink = new InterceptingSink(new LocalFileSink(root)) { AfterCommit = _ => cts.Cancel() };

        // Act
        await Should.ThrowAsync<OperationCanceledException>(() => RunAsync(sink, Options(0, Patients, partSize: PartSize, force: true), cts.Token));

        // Assert: the old manifest must not vouch for parts the forced run has started replacing.
        ManifestExists(root, 0).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenStalePartsOfIncompleteShard_WhenRegenerated_ThenOnlyThatShardsStalePartsRemoved()
    {
        // Arrange
        string root = _temp.Sub("stale");
        string[] stale =
        [
            "Patient/patient/s000000-p0042.ndjson",
            "Patient/patient/s000000-p0000.ndjson.gz",
            "Organization/organization/s000000-p0007.ndjson",
        ];
        const string otherShard = "Patient/patient/s000001-p0000.ndjson";
        foreach (string path in stale.Append(otherShard))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FullPath(root, path))!);
            await File.WriteAllTextAsync(FullPath(root, path), "{}\n");
        }

        // Act
        int exit = await RunAsync(root, Options(0, 3));

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        Files(root).ShouldNotContain(path => stale.Contains(path));
        Files(root).ShouldContain(otherShard);
        ReadManifest(root, 0).Parts.Select(p => p.Path).ShouldBe(PartFiles(root).Where(path => path != otherShard), ignoreOrder: true);
    }

    [Fact]
    public async Task GivenTempFilesOfAKilledRun_WhenTheShardIsRegenerated_ThenOnlyThatShardsAreRemoved()
    {
        // Arrange
        string root = _temp.Sub("killed");
        const string Random = "0123456789abcdef0123456789abcdef";
        string[] stale =
        [
            $"Patient/patient/s000000-p0042.ndjson.{Random}.tmp",
            $"Patient/patient/s000000-p0000.ndjson.gz.{Random}.tmp",
            $"{RunLayout.LedgerPath(0)}.{Random}.tmp",
            $"{RunLayout.ManifestPath(0)}.{Random}.tmp",
        ];
        string[] kept =
        [
            $"Patient/patient/s000001-p0000.ndjson.{Random}.tmp",
            $"{RunLayout.LedgerPath(1)}.{Random}.tmp",
            $"{RunLayout.ManifestPath(1)}.{Random}.tmp",
            $"{RunLayout.PlanFile}.{Random}.tmp",
            "Patient/patient/s000000-notes.tmp",
        ];
        foreach (string path in stale.Concat(kept))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FullPath(root, path))!);
            await File.WriteAllTextAsync(FullPath(root, path), "{}\n");
        }

        // Act
        int exit = await RunAsync(root, Options(0, 3));

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        Files(root).Where(path => path.EndsWith(".tmp", StringComparison.Ordinal)).ShouldBe(kept, ignoreOrder: true);
    }

    [Fact]
    public async Task GivenPartWriteAndItsDiscardBothFail_WhenRun_ThenTheWriteFailurePropagatesAndTheDiscardFailureIsReported()
    {
        // Arrange
        string root = _temp.Sub("double-failure");
        var sink = new InterceptingSink(new LocalFileSink(root))
        {
            BeforeWrite = _ => throw new IOException("disk full"),
            AfterDispose = path => throw new IOException($"could not delete {path}"),
        };
        using var error = new StringWriter();

        // Act
        IOException exception = await Should.ThrowAsync<IOException>(() => Runner(sink, Options(0, 3), error).RunAsync(CancellationToken.None));

        // Assert
        exception.Message.ShouldBe("disk full");
        error.ToString().ShouldContain("could not delete");
        error.ToString().ShouldContain("reporting the earlier failure instead");
        ManifestExists(root, 0).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenCancelledWhileTheDiscardFails_WhenRun_ThenCancellationPropagatesAndTheDiscardFailureIsReported()
    {
        // Arrange: cancel on the first write, so the open part is discarded, and fail that discard.
        string root = _temp.Sub("cancel-double-failure");
        using var cts = new CancellationTokenSource();
        var sink = new InterceptingSink(new LocalFileSink(root))
        {
            BeforeWrite = _ =>
            {
                cts.Cancel();
                cts.Token.ThrowIfCancellationRequested();
            },
            AfterDispose = path => throw new IOException($"could not delete {path}"),
        };
        using var error = new StringWriter();

        // Act / Assert
        await Should.ThrowAsync<OperationCanceledException>(() => Runner(sink, Options(0, 3), error).RunAsync(cts.Token));
        error.ToString().ShouldContain("could not delete");
    }

    [Theory]
    [InlineData("ledger commit")]
    [InlineData("shard manifest")]
    public async Task GivenALateWriteFails_WhenRunThenRetried_ThenTheFailurePropagatesWithoutCompletionOrTempAndTheRetryIsClean(string failing)
    {
        // Arrange
        string clean = _temp.Sub("late-clean");
        (await RunAsync(clean, Options(0, Patients, partSize: PartSize, ledgerCap: 1_000_000))).ShouldBe(ExitCodes.Ok);
        string root = _temp.Sub("late-failing");
        var sink = new InterceptingSink(new LocalFileSink(root))
        {
            BeforeCommit = path =>
            {
                if (failing == "ledger commit" && path == RunLayout.LedgerPath(0))
                {
                    throw new IOException("ledger disk full");
                }
            },
            BeforeWriteSmallFile = path =>
            {
                if (failing == "shard manifest" && path == RunLayout.ManifestPath(0))
                {
                    throw new IOException("manifest disk full");
                }
            },
        };

        // Act
        IOException exception = await Should.ThrowAsync<IOException>(() => RunAsync(sink, Options(0, Patients, partSize: PartSize, ledgerCap: 1_000_000)));
        bool manifestAfterFailure = ManifestExists(root, 0);
        string[] filesAfterFailure = Files(root);
        int retry = await RunAsync(root, Options(0, Patients, partSize: PartSize, ledgerCap: 1_000_000));

        // Assert
        exception.Message.ShouldContain("disk full");
        manifestAfterFailure.ShouldBeFalse();
        filesAfterFailure.ShouldAllBe(path => !path.EndsWith(".tmp", StringComparison.Ordinal));
        retry.ShouldBe(ExitCodes.Ok);
        Checksums(root).ShouldBe(Checksums(clean));
    }

    private static ShardRunner Runner(IRunSink sink, RunOptions options, TextWriter error) =>
        new(sink, CohortEngine.Create(RunModel, new EngineOptions(Seed)), options, TextWriter.Null, error);

    private static bool AllPartsEndWithNewline(string root) =>
        PartFiles(root).All(path => File.ReadAllBytes(FullPath(root, path)) is [.., (byte)'\n']);

    private async Task<CappedRun> RunWithMaxBytes(long maxBytes)
    {
        string root = _temp.Sub($"capped-{maxBytes}");
        int exit = await RunAsync(root, Options(0, Patients, partSize: PartSize, maxBytes: maxBytes));
        return new CappedRun(root, exit, ManifestExists(root, 0), AllPartsEndWithNewline(root), Checksums(root));
    }

    private async Task<SortedDictionary<string, string>> CancelThenRerun()
    {
        // Arrange: cancel right after the second part commits, i.e. mid-shard with rolled parts on disk.
        string root = _temp.Sub("cancelled");
        using var cts = new CancellationTokenSource();
        int commits = 0;
        var sink = new InterceptingSink(new LocalFileSink(root))
        {
            AfterCommit = _ =>
            {
                if (++commits == 2)
                {
                    cts.Cancel();
                }
            },
        };

        // Act
        await Should.ThrowAsync<OperationCanceledException>(() => RunAsync(sink, Options(0, Patients, partSize: PartSize), cts.Token));
        ManifestExists(root, 0).ShouldBeFalse();
        AllPartsEndWithNewline(root).ShouldBeTrue();
        Files(root).ShouldAllBe(path => !path.EndsWith(".tmp", StringComparison.Ordinal));
        PartFiles(root).Length.ShouldBe(2);

        (await RunAsync(root, Options(0, Patients, partSize: PartSize))).ShouldBe(ExitCodes.Ok);
        return Checksums(root);
    }

    private async Task<SortedDictionary<string, string>> CleanRunChecksums()
    {
        string root = _temp.Sub("clean");
        if (!ManifestExists(root, 0))
        {
            (await RunAsync(root, Options(0, Patients, partSize: PartSize))).ShouldBe(ExitCodes.Ok);
        }

        return Checksums(root);
    }

    private async Task<CliResult> RunCli(string commandLine)
    {
        string root = _temp.Sub("cli");
        string[] args = commandLine.Split(' ').Select(arg => arg.Replace("{tmp}", root, StringComparison.Ordinal)).ToArray();
        int exit = await Program.Main(args);
        return new CliResult(exit, Files(root));
    }

    private sealed record CappedRun(string Root, int ExitCode, bool ManifestExists, bool AllPartsEndWithNewline, SortedDictionary<string, string> Checksums);

    private sealed record CliResult(int Exit, string[] Files);
}
