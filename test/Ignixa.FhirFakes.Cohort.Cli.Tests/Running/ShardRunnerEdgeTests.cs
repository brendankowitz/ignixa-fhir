// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Running;

/// <summary>Review Focus #3: degenerate shards yield valid zero-count manifests and never empty part files.</summary>
public sealed class ShardRunnerEdgeTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task GivenZeroPatients_WhenRun_ThenZeroManifestAndNoParts() =>
        (await RunAndRead(0)).ShouldSatisfyAllConditions(
            r => r.Exit.ShouldBe(ExitCodes.Ok),
            r => r.Parts.ShouldBeEmpty(),
            r => r.Manifest.Parts.ShouldBeEmpty(),
            r => r.Manifest.Kinds.Count.ShouldBe(ResourceKinds.All.Count),
            r => r.Manifest.Kinds.Values.ShouldAllBe(k => k.Resources == 0 && k.Bytes == 0)); // RF3

    [Fact]
    public async Task GivenOnePatient_WhenRun_ThenNoEmptyPartFilesAndAbsentKindsHaveZeroTotals()
    {
        // Act
        RunResult result = await RunAndRead(1);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok);
        result.Parts.ShouldNotBeEmpty();
        result.Parts.ShouldAllBe(path => new FileInfo(FullPath(result.Root, path)).Length > 0);
        result.Manifest.Kinds.Count.ShouldBe(ResourceKinds.All.Count);
        foreach (ResourceKindInfo kind in ResourceKinds.All)
        {
            bool hasParts = result.Parts.Any(path => KindOf(path) == kind.Kind);
            (result.Manifest.Kinds[kind.Name].Resources > 0).ShouldBe(hasParts, kind.Name);
        }

        // One patient never produces every kind, so at least one kind exercises the zero path.
        result.Manifest.Kinds.Values.ShouldContain(k => k.Resources == 0 && k.Bytes == 0);
    }

    [Fact]
    public async Task GivenMoreShardsThanPatients_WhenEmptyShardRun_ThenZeroManifestAndNoParts()
    {
        // Arrange
        string root = _temp.Sub("empty-shard");
        (long first, long end) = ShardMath.Range(1, 3, 2);

        // Act
        int exit = await RunAsync(root, Options(first, end, shard: 2));

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        PartFiles(root).ShouldBeEmpty();
        ReadManifest(root, 2).ShouldSatisfyAllConditions(
            m => (m.FirstPatient, m.EndPatient).ShouldBe((1L, 1L)),
            m => m.Kinds.Values.ShouldAllBe(k => k.Resources == 0));
    }

    [Fact]
    public async Task GivenMoreWorkersThanPatients_WhenRun_ThenSameOutputAsOneWorker()
    {
        // Arrange
        string many = _temp.Sub("many");
        string one = _temp.Sub("one");

        // Act
        (await RunAsync(many, Options(5, 8, parallelism: 16))).ShouldBe(ExitCodes.Ok);
        (await RunAsync(one, Options(5, 8, parallelism: 1))).ShouldBe(ExitCodes.Ok);

        // Assert
        Checksums(many).ShouldBe(Checksums(one));
    }

    [Fact]
    public async Task GivenZeroMaxPatients_WhenZeroPatientShardRun_ThenNotRefused() =>
        (await RunAsync(_temp.Sub("zero-cap"), Options(0, 0, maxPatients: 0, maxBytes: 0))).ShouldBe(ExitCodes.Ok);

    private async Task<RunResult> RunAndRead(long patients)
    {
        string root = _temp.Sub($"run-{patients}");
        int exit = await RunAsync(root, Options(0, patients));
        return new RunResult(root, exit, PartFiles(root), ReadManifest(root, 0));
    }

    private sealed record RunResult(string Root, int Exit, string[] Parts, ShardManifest Manifest);
}
