// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Cli.Corpus;
using Ignixa.FhirFakes.Cohort.Cli.Running;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Operations;
using Ignixa.FhirFakes.DataQuality;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Running;

/// <summary>
/// Fault ground truth of a shard: the manifest counts every fault injected into the shard's written output, and the
/// optional ledger lists them, one line per fault in emission order, up to its cap.
/// </summary>
public sealed class ShardRunnerLedgerTests : IDisposable
{
    private const long Patients = 12;

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task GivenRunWithoutLedger_WhenManifestRead_ThenFaultCountsAreTheEnginesCountsAndNoLedgerIsWritten()
    {
        // Arrange
        string root = _temp.Sub("run");
        var counter = new FaultCounter();
        CohortEngine engine = CohortEngine.Create(RunModel, new EngineOptions(Seed));
        for (long i = 0; i < Patients; i++)
        {
            engine.GeneratePatient(i, new NullResourceWriter(), counter);
        }

        // Act
        (await RunAsync(root, Options(0, Patients, parallelism: 3))).ShouldBe(ExitCodes.Ok);

        // Assert
        counter.Counts.Count.ShouldBeGreaterThan(3, "the default model is messy");
        ReadManifest(root, 0).FaultCounts.ShouldBe(counter.Counts);
        Files(root).ShouldNotContain(path => path.StartsWith("_ledger/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenLedgerUnderItsCap_WhenRun_ThenItListsEveryFaultInEmissionOrderAndSumsToTheManifestCounts()
    {
        // Arrange
        string root = _temp.Sub("run");
        var expected = new List<(string, string, string)>();
        CohortEngine engine = CohortEngine.Create(RunModel, new EngineOptions(Seed));
        var ledger = new ListLedger(expected);
        for (long i = 0; i < Patients; i++)
        {
            engine.GeneratePatient(i, new NullResourceWriter(), ledger);
        }

        // Act
        (await RunAsync(root, Options(0, Patients, parallelism: 3, ledgerCap: 100_000))).ShouldBe(ExitCodes.Ok);

        // Assert
        (string Kind, string Id, string Fault)[] lines = ReadLedger(root, 0);
        lines.ShouldBe(expected);
        ReadManifest(root, 0).FaultCounts.ShouldBe(
            lines.GroupBy(line => line.Fault).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group => KeyValuePair.Create(group.Key, (long)group.Count())));
    }

    [Fact]
    public async Task GivenLedgerCap_WhenReached_ThenTheLedgerStopsThereAndTheManifestStillCountsEveryFault()
    {
        // Arrange
        string full = _temp.Sub("full");
        string capped = _temp.Sub("capped");
        var output = new StringWriter();
        (await RunAsync(full, Options(0, Patients, ledgerCap: 100_000))).ShouldBe(ExitCodes.Ok);

        // Act
        int exit = await new ShardRunner(
            new LocalFileSink(capped),
            CohortEngine.Create(RunModel, new EngineOptions(Seed)),
            Options(0, Patients, ledgerCap: 25),
            output,
            TextWriter.Null).RunAsync(CancellationToken.None);

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        (string Kind, string Id, string Fault)[] all = ReadLedger(full, 0);
        all.Length.ShouldBeGreaterThan(25);
        ReadLedger(capped, 0).ShouldBe(all[..25]);
        ReadManifest(capped, 0).FaultCounts.ShouldBe(ReadManifest(full, 0).FaultCounts);
        ReadManifest(capped, 0).FaultCounts.Values.Sum().ShouldBe(all.Length);
        output.ToString().ShouldContain($"--ledger-cap 25");
    }

    [Fact]
    public async Task GivenLedger_WhenRunWithParallelismOneAndEight_ThenIdenticalLedgersAndManifests()
    {
        // Arrange
        string one = _temp.Sub("p1");
        string eight = _temp.Sub("p8");

        // Act
        (await RunAsync(one, Options(0, Patients, parallelism: 1, ledgerCap: 100_000))).ShouldBe(ExitCodes.Ok);
        (await RunAsync(eight, Options(0, Patients, parallelism: 8, ledgerCap: 100_000))).ShouldBe(ExitCodes.Ok);

        // Assert
        Checksums(eight).ShouldBe(Checksums(one));
        Checksums(one).Keys.ShouldContain(RunLayout.LedgerPath(0));
    }

    [Fact]
    public async Task GivenShardWithLedger_WhenForcedRerunWithoutLedger_ThenTheOldLedgerIsRemoved()
    {
        // Arrange
        string root = _temp.Sub("run");
        (await RunAsync(root, Options(0, 3, ledgerCap: 100_000))).ShouldBe(ExitCodes.Ok);
        File.Exists(FullPath(root, RunLayout.LedgerPath(0))).ShouldBeTrue();

        // Act
        (await RunAsync(root, Options(0, 3, force: true))).ShouldBe(ExitCodes.Ok);

        // Assert
        File.Exists(FullPath(root, RunLayout.LedgerPath(0))).ShouldBeFalse();
        ManifestExists(root, 0).ShouldBeTrue();
    }

    [Fact]
    public async Task GivenCompleteShardWithoutLedger_WhenRerunWithLedger_ThenRefusedWithAdviceOnStandardErrorAndNothingWritten()
    {
        // Arrange
        string root = _temp.Sub("run");
        (await RunAsync(root, Options(0, 2))).ShouldBe(ExitCodes.Ok);
        SortedDictionary<string, string> before = Checksums(root);
        var output = new StringWriter();
        var error = new StringWriter();

        // Act
        int exit = await new ShardRunner(
            new LocalFileSink(root),
            CohortEngine.Create(RunModel, new EngineOptions(Seed)),
            Options(0, 2, ledgerCap: 100_000),
            output,
            error).RunAsync(CancellationToken.None);

        // Assert
        exit.ShouldBe(ExitCodes.Refused);
        Checksums(root).ShouldBe(before);
        output.ToString().ShouldBeEmpty();
        error.ToString().ShouldSatisfyAllConditions(
            e => e.ShouldContain("Refusing shard 0"),
            e => e.ShouldContain("without a fault ledger"),
            e => e.ShouldContain("--force"));
    }

    [Fact]
    public async Task GivenCompleteShardWithLedger_WhenRerunWithLedger_ThenSkipped()
    {
        // Arrange
        string root = _temp.Sub("run");
        (await RunAsync(root, Options(0, 2, ledgerCap: 100_000))).ShouldBe(ExitCodes.Ok);
        SortedDictionary<string, string> before = Checksums(root);

        // Act
        int exit = await RunAsync(root, Options(0, 2, ledgerCap: 100_000));

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        Checksums(root).ShouldBe(before);
    }

    [Theory]
    [InlineData(6, ExitCodes.Refused)]
    [InlineData(100_000, ExitCodes.Refused)]
    [InlineData(5, ExitCodes.Ok)]
    [InlineData(3, ExitCodes.Ok)]
    public async Task GivenALedgerCutShortAtFiveLines_WhenRerun_ThenRefusedOnlyWhenTheCapAllowsMore(long ledgerCap, int expected)
    {
        // Arrange
        string root = _temp.Sub("run");
        (await RunAsync(root, Options(0, Patients, ledgerCap: 5))).ShouldBe(ExitCodes.Ok);
        ReadLedger(root, 0).Length.ShouldBe(5);
        ReadManifest(root, 0).FaultCounts.Values.Sum().ShouldBeGreaterThan(6);
        SortedDictionary<string, string> before = Checksums(root);
        var error = new StringWriter();

        // Act
        int exit = await new ShardRunner(
            new LocalFileSink(root),
            CohortEngine.Create(RunModel, new EngineOptions(Seed)),
            Options(0, Patients, ledgerCap: ledgerCap),
            TextWriter.Null,
            error).RunAsync(CancellationToken.None);

        // Assert
        exit.ShouldBe(expected);
        Checksums(root).ShouldBe(before);
        if (expected == ExitCodes.Refused)
        {
            error.ToString().ShouldSatisfyAllConditions(
                e => e.ShouldContain("Refusing shard 0"),
                e => e.ShouldContain($"--ledger-cap {ledgerCap}"),
                e => e.ShouldContain("--force"));
        }
    }

    [Fact]
    public async Task GivenACompleteLedger_WhenRerunWithALargerCap_ThenSkipped()
    {
        // Arrange
        string root = _temp.Sub("run");
        (await RunAsync(root, Options(0, 2, ledgerCap: 100_000))).ShouldBe(ExitCodes.Ok);

        // Act
        int exit = await RunAsync(root, Options(0, 2, ledgerCap: 200_000));

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
    }

    [Fact]
    public async Task GivenLedger_WhenMaxBytesStopsTheShard_ThenNoLedgerOrTempFileIsLeft()
    {
        // Arrange
        string root = _temp.Sub("run");

        // Act
        int exit = await RunAsync(root, Options(0, 6, maxBytes: 200_000, ledgerCap: 100_000));

        // Assert
        exit.ShouldBe(ExitCodes.Refused);
        ManifestExists(root, 0).ShouldBeFalse();
        Files(root).ShouldNotContain(path => path.StartsWith("_ledger/", StringComparison.Ordinal) || path.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenRunWithLedger_WhenReadAsACorpus_ThenOnlyThePartsAreRead()
    {
        // Arrange
        string root = _temp.Sub("run");
        (await RunAsync(root, Options(0, 3, ledgerCap: 100_000))).ShouldBe(ExitCodes.Ok);
        ReadLedger(root, 0).ShouldNotBeEmpty();
        var reader = new CorpusReader();

        // Act
        long records = 0;
        await foreach (CorpusRecord _ in reader.ReadAsync(root, CancellationToken.None))
        {
            records++;
        }

        // Assert
        ShardManifest manifest = ReadManifest(root, 0);
        records.ShouldBe(manifest.Kinds.Values.Sum(kind => kind.Resources));
        reader.Files.ShouldBe(manifest.Parts.Count);
    }

    private sealed class ListLedger(List<(string, string, string)> lines) : IFaultLedger
    {
        public void Record(ResourceKind kind, string resourceId, FaultKind fault) =>
            lines.Add((ResourceKinds.Get(kind).Name, resourceId, fault.ToString()));
    }
}
