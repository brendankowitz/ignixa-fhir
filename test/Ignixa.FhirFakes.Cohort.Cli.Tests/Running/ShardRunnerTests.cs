// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Security.Cryptography;
using Ignixa.FhirFakes.Cohort.Cli.Running;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Running;

public sealed class ShardRunnerTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData(10_000L, true, nameof(ShardPreflight.Generate))]
    [InlineData(10_000L, false, nameof(ShardPreflight.AlreadyComplete))]
    [InlineData(0L, true, nameof(ShardPreflight.Refused))]
    public async Task GivenCompleteShard_WhenPreflighted_ThenDecidesWithoutTouchingTheRun(long maxPatients, bool force, string expected)
    {
        // Arrange
        string root = _temp.Sub("run");
        (await RunAsync(root, Options(0, 2))).ShouldBe(ExitCodes.Ok);
        SortedDictionary<string, string> before = Checksums(root);
        var runner = new ShardRunner(
            new LocalFileSink(root),
            CohortEngine.Create(RunModel, new EngineOptions(Seed)),
            Options(0, 2, maxPatients: maxPatients, force: force),
            TextWriter.Null,
            TextWriter.Null);

        // Act
        ShardPreflight preflight = await runner.PreflightAsync(CancellationToken.None);

        // Assert
        preflight.ToString().ShouldBe(expected);
        Checksums(root).ShouldBe(before);
    }

    [Fact]
    public async Task GivenThreeShards_WhenConcatenatedPerType_ThenEqualSingleRun() =>
        (await ConcatShards(30, 3)).ShouldBe(await SingleRun(30)); // G2

    [Fact]
    public async Task GivenHeavyTailCap_WhenRun_ThenManifestCountsTruncatedResources()
    {
        // Arrange
        string root = _temp.Sub("run");
        EffectiveModel capped = Patched("""{"volumes":{"maxResourcesPerPatient":400}}""");
        CohortEngine engine = CohortEngine.Create(capped, new EngineOptions(Seed));
        long expected = 0;
        for (long i = 0; i < 12; i++)
        {
            expected += engine.GeneratePatient(i, new NullResourceWriter());
        }

        // Act
        (await RunAsync(new LocalFileSink(root), Options(0, 12, parallelism: 3), capped)).ShouldBe(ExitCodes.Ok);

        // Assert
        expected.ShouldBeGreaterThan(0, "the sample must hold patients above the cap");
        ReadManifest(root, 0).Truncations.ShouldBe(expected);
        (await RunAsync(_temp.Sub("uncapped"), Options(0, 12))).ShouldBe(ExitCodes.Ok);
        ReadManifest(_temp.Sub("uncapped"), 0).Truncations.ShouldBe(0);
    }

    [Fact]
    public async Task GivenParallelismOneAndEight_WhenRun_ThenIdenticalBytesAndChecksums()
    {
        // Arrange
        string one = _temp.Sub("p1");
        string eight = _temp.Sub("p8");

        // Act
        (await RunAsync(one, Options(0, 25, parallelism: 1, partSize: 200_000))).ShouldBe(ExitCodes.Ok);
        (await RunAsync(eight, Options(0, 25, parallelism: 8, partSize: 200_000))).ShouldBe(ExitCodes.Ok);

        // Assert
        Checksums(eight).ShouldBe(Checksums(one));
        Checksums(one).Count.ShouldBeGreaterThan(2);
    }

    [Fact]
    public async Task GivenRun_WhenManifestRead_ThenItDescribesTheRunAndEveryPart()
    {
        // Arrange
        string root = _temp.Sub("run");

        // Act
        (await RunAsync(root, Options(3, 13, shard: 2, partSize: 300_000))).ShouldBe(ExitCodes.Ok);

        // Assert
        ShardManifest manifest = ReadManifest(root, 2);
        manifest.ShouldSatisfyAllConditions(
            m => (m.ShardIndex, m.FirstPatient, m.EndPatient).ShouldBe((2, 3L, 13L)),
            m => (m.Seed, m.ModelHash, m.EngineVersion).ShouldBe((Seed, RunModel.Hash, CohortInfo.EngineVersion)),
            m => (m.Compressed, m.Truncations).ShouldBe((false, 0L)),
            m => m.FaultCounts.ShouldNotBeEmpty("the default model's default messiness is on"),
            m => m.Kinds.Keys.ShouldBe(ResourceKinds.All.Select(k => k.Name).Order(StringComparer.Ordinal)),
            m => m.Parts.Select(p => p.Path).ShouldBe(PartFiles(root), ignoreOrder: true),
            m => m.Parts.ShouldAllBe(p => p.Sha256 == Sha256Of(root, p.Path) && p.Bytes == new FileInfo(FullPath(root, p.Path)).Length),
            m => m.Parts.ShouldAllBe(p => p.Resources == File.ReadAllBytes(FullPath(root, p.Path)).Count(b => b == (byte)'\n')),
            m => m.Parts.Select(p => p.Path).ShouldBe(
                m.Parts.OrderBy(p => KindIndex(p.Kind)).ThenBy(p => p.Path, StringComparer.Ordinal).Select(p => p.Path)));

        foreach ((string name, KindTotals totals) in manifest.Kinds)
        {
            PartRecord[] parts = manifest.Parts.Where(p => p.Kind == name).ToArray();
            totals.ShouldBe(new KindTotals(parts.Sum(p => p.Resources), parts.Sum(p => p.Bytes)), name);
        }

        manifest.Kinds.Values.Sum(k => k.Resources).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task GivenOneBytePartSize_WhenRun_ThenEachPartHoldsExactlyOnePatientsResourcesOfItsKind()
    {
        // Arrange
        string root = _temp.Sub("tiny");
        byte[][][] expected = PerPatientNdjson(0, 12);

        // Act
        (await RunAsync(root, Options(0, 12, partSize: 1))).ShouldBe(ExitCodes.Ok);

        // Assert: rolling happens only at patient boundaries, so every non-empty (patient, kind) is one whole part.
        foreach (ResourceKindInfo kind in ResourceKinds.All)
        {
            byte[][] parts = PartFiles(root).Where(path => KindOf(path) == kind.Kind).Order(StringComparer.Ordinal).Select(path => ReadPart(root, path)).ToArray();
            byte[][] patients = expected.Select(patient => patient[(int)kind.Kind]).Where(bytes => bytes.Length > 0).ToArray();
            parts.ShouldBe(patients, kind.Name);
        }
    }

    [Fact]
    public async Task GivenSmallPartSize_WhenRun_ThenPartsRollOnlyAfterExceedingItAndAtPatientBoundaries()
    {
        // Arrange
        const long partSize = 150_000;
        string root = _temp.Sub("roll");
        byte[][][] expected = PerPatientNdjson(0, 20);

        // Act
        (await RunAsync(root, Options(0, 20, partSize: partSize))).ShouldBe(ExitCodes.Ok);

        // Assert
        foreach (ResourceKindInfo kind in ResourceKinds.All)
        {
            long[] partLengths = PartFiles(root).Where(path => KindOf(path) == kind.Kind).Order(StringComparer.Ordinal)
                .Select(path => new FileInfo(FullPath(root, path)).Length).ToArray();
            var patientBoundaries = new HashSet<long>();
            long offset = 0;
            foreach (byte[][] patient in expected)
            {
                offset += patient[(int)kind.Kind].Length;
                patientBoundaries.Add(offset);
            }

            long partEnd = 0;
            for (int i = 0; i < partLengths.Length; i++)
            {
                partEnd += partLengths[i];
                patientBoundaries.ShouldContain(partEnd, $"{kind.Name} part {i} ends mid-patient");
                if (i < partLengths.Length - 1)
                {
                    partLengths[i].ShouldBeGreaterThanOrEqualTo(partSize, $"{kind.Name} part {i} rolled early");
                }
            }
        }

        PartFiles(root).Length.ShouldBeGreaterThan(ResourceKinds.All.Count(k => expected.Any(p => p[(int)k.Kind].Length > 0)));
    }

    [Fact]
    public async Task GivenCompletedShard_WhenRerun_ThenSkippedWithoutTouchingFiles()
    {
        // Arrange
        string root = _temp.Sub("skip");
        (await RunAsync(root, Options(0, 5))).ShouldBe(ExitCodes.Ok);
        string part = FullPath(root, PartFiles(root)[0]);
        byte[] tampered = await File.ReadAllBytesAsync(part);
        tampered[0] = (byte)'X'; // The same length: a skip checks part lengths, not contents.
        await File.WriteAllBytesAsync(part, tampered);
        SortedDictionary<string, string> before = Checksums(root);

        // Act
        int exit = await RunAsync(root, Options(0, 5, parallelism: 2));

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        Checksums(root).ShouldBe(before);
    }

    [Fact]
    public async Task GivenCompletedShard_WhenRerunWithForce_ThenRegeneratedIdentically()
    {
        // Arrange
        string root = _temp.Sub("force");
        (await RunAsync(root, Options(0, 5))).ShouldBe(ExitCodes.Ok);
        SortedDictionary<string, string> clean = Checksums(root);
        await File.WriteAllTextAsync(FullPath(root, PartFiles(root)[0]), "tampered\n");

        // Act
        int exit = await RunAsync(root, Options(0, 5, force: true));

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        Checksums(root).ShouldBe(clean);
    }

    [Fact]
    public async Task GivenCompletedShardForDifferentRange_WhenRunWithoutForce_ThenMismatchAndNothingChanged()
    {
        // Arrange
        string root = _temp.Sub("mismatch");
        (await RunAsync(root, Options(0, 5))).ShouldBe(ExitCodes.Ok);
        SortedDictionary<string, string> before = Checksums(root);

        // Act
        int exit = await RunAsync(root, Options(0, 6));

        // Assert
        exit.ShouldBe(ExitCodes.Mismatch);
        Checksums(root).ShouldBe(before);
    }

    [Fact]
    public async Task GivenUnreadableManifest_WhenRunWithoutForce_ThenMismatch()
    {
        // Arrange
        string root = _temp.Sub("corrupt");
        (await RunAsync(root, Options(0, 2))).ShouldBe(ExitCodes.Ok);
        await File.WriteAllTextAsync(FullPath(root, RunLayout.ManifestPath(0)), "{}");

        // Act / Assert
        (await RunAsync(root, Options(0, 2))).ShouldBe(ExitCodes.Mismatch);
    }

    [Fact]
    public async Task GivenCompress_WhenRun_ThenGzipPartsHoldTheUncompressedRunAndManifestHashesStoredBytes()
    {
        // Arrange
        string plain = _temp.Sub("plain");
        string gzip = _temp.Sub("gzip");

        // Act
        (await RunAsync(plain, Options(0, 10, partSize: 200_000))).ShouldBe(ExitCodes.Ok);
        (await RunAsync(gzip, Options(0, 10, partSize: 200_000, compress: true))).ShouldBe(ExitCodes.Ok);

        // Assert
        ShardManifest plainManifest = ReadManifest(plain, 0);
        ShardManifest gzipManifest = ReadManifest(gzip, 0);
        PartFiles(gzip).ShouldAllBe(path => path.EndsWith(".ndjson.gz", StringComparison.Ordinal));
        PartFiles(gzip).ShouldBe(PartFiles(plain).Select(path => path + ".gz"));
        ConcatenatedByKind(gzip).ShouldBe(ConcatenatedByKind(plain));
        gzipManifest.ShouldSatisfyAllConditions(
            m => m.Compressed.ShouldBeTrue(),
            m => m.Kinds.ShouldBe(plainManifest.Kinds),
            m => m.Parts.Select(p => (p.Bytes, p.Resources)).ShouldBe(plainManifest.Parts.Select(p => (p.Bytes, p.Resources))),
            m => m.Parts.ShouldAllBe(p => p.Sha256 == Sha256Of(gzip, p.Path)));
    }

    private static string Sha256Of(string root, string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(FullPath(root, path))));

    private static int KindIndex(string name) => (int)ResourceKinds.All.Single(k => k.Name == name).Kind;

    private async Task<SortedDictionary<string, string>> ConcatShards(long patients, int shards)
    {
        string root = _temp.Sub($"shards-{shards}");
        await RunShardsAsync(root, patients, shards, partSize: 100_000);
        return ConcatenatedByKind(root);
    }

    private async Task<SortedDictionary<string, string>> SingleRun(long patients)
    {
        string root = _temp.Sub("single");
        await RunShardsAsync(root, patients, 1);
        return ConcatenatedByKind(root);
    }
}
