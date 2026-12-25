// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

/// <summary>
/// <c>manifest merge</c> turns the shard manifests of a run made shard by shard into the run's import manifest and totals.
/// </summary>
public sealed class ManifestCommandTests : IDisposable
{
    // CI scale, as in RunHarness.
    private static readonly string[] ModelFlags = ["--density", "chart=0.1"];

    private readonly TempDirectory _temp = new();
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public void Dispose()
    {
        _temp.Dispose();
        _output.Dispose();
        _error.Dispose();
    }

    [Theory]
    [InlineData]
    [InlineData("--url-prefix", "https://account.example.org/container/run")]
    public async Task GivenAWholeRun_WhenMerged_ThenTheImportManifestIsTheOneRunWrote(params string[] urlPrefix)
    {
        // Arrange
        string run = _temp.Sub("whole");
        await RunAsync(["--patients", "3", "--out", run, .. urlPrefix]);
        string importManifest = FullPath(run, RunLayout.ImportManifestFile);
        byte[] written = await File.ReadAllBytesAsync(importManifest);
        File.Delete(importManifest);

        // Act
        int exit = await MergeAsync(["--run", run, .. urlPrefix]);

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        (await File.ReadAllBytesAsync(importManifest)).ShouldBe(written);
    }

    [Fact]
    public async Task GivenThreeShards_WhenMerged_ThenTheInputsListEveryPartAndReadBackAsTheWholeRunPerKind()
    {
        // Arrange
        string sharded = _temp.Sub("sharded");
        string whole = _temp.Sub("whole");
        for (int shard = 0; shard < 3; shard++)
        {
            await RunAsync(["--patients", "7", "--shard", $"{shard}/3", "--out", sharded, .. ModelFlags]);
        }

        await RunAsync(["--patients", "7", "--out", whole, .. ModelFlags]);

        // Act
        int exit = await MergeAsync("--run", sharded);

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        List<(string Type, string Url)> inputs = ImportInputs(sharded);
        string prefix = new Uri(Path.GetFullPath(sharded)).AbsoluteUri;
        PartRecord[] parts = [.. Enumerable.Range(0, 3).SelectMany(shard => ReadManifest(sharded, shard).Parts)];
        inputs.ShouldBe([.. parts.Select(part => (ResourceKinds.All.Single(info => info.Name == part.Kind).ResourceType, $"{prefix}/{part.Path}"))]);
        ReadByKind(inputs).ShouldBe(ReadByKind(ImportInputs(whole)));
    }

    [Fact]
    public async Task GivenThreeShards_WhenMerged_ThenTheTotalsSummaryCoversTheWholeRun()
    {
        // Arrange
        string run = _temp.Sub("sharded");
        for (int shard = 0; shard < 3; shard++)
        {
            await RunAsync(["--patients", "7", "--shard", $"{shard}/3", "--out", run, .. ModelFlags]);
        }

        ShardManifest[] manifests = [.. Enumerable.Range(0, 3).Select(shard => ReadManifest(run, shard))];

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        string summary = _output.ToString();
        summary.ShouldContain("3 shards, patients [0, 7)");
        summary.ShouldContain($"{manifests.Sum(m => m.Kinds.Values.Sum(k => k.Resources))} resources");
        summary.ShouldContain($"{manifests.Sum(m => m.Parts.Count)} parts");
        summary.ShouldContain($"{manifests.Sum(m => m.FaultCounts.Values.Sum())} faults");
        long labResources = manifests.Sum(m => m.Kinds.TryGetValue("LabObservation", out KindTotals? totals) ? totals.Resources : 0);
        summary.ShouldContain($"LabObservation: {labResources} resources");
        summary.ShouldContain(RunLayout.ImportManifestFile);
    }

    [Fact]
    public async Task GivenShardsOfDifferentModels_WhenMerged_ThenExitThreeAndNothingWritten()
    {
        // Arrange
        string run = _temp.Sub("mixed");
        string other = _temp.Sub("other-model");
        await RunAsync(["--patients", "4", "--shard", "0/2", "--out", run, .. ModelFlags]);
        await RunAsync(["--patients", "4", "--shard", "1/2", "--out", other, "--density", "chart=0.2"]);
        foreach (string path in Files(other).Where(path => path != RunLayout.EffectiveModelFile))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FullPath(run, path))!);
            File.Copy(FullPath(other, path), FullPath(run, path));
        }

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Mismatch);
        _error.ToString().ShouldContain("model hash");
        File.Exists(FullPath(run, RunLayout.ImportManifestFile)).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAMissingShard_WhenMerged_ThenRefusedWithExitTwoNamingItAndNothingWritten()
    {
        // Arrange
        string run = _temp.Sub("gap");
        await RunAsync(["--patients", "6", "--shard", "0/3", "--out", run, .. ModelFlags]);
        await RunAsync(["--patients", "6", "--shard", "2/3", "--out", run, .. ModelFlags]);

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Refused);
        _error.ToString().ShouldContain("shard 1");
        File.Exists(FullPath(run, RunLayout.ImportManifestFile)).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAPlannedRunMissingItsLastShard_WhenMerged_ThenRefusedWithExitTwoAndNothingWritten()
    {
        // Arrange
        string run = _temp.Sub("planned");
        string plan = await WritePlanAsync(shards: 2, CohortInfo.EngineVersion);
        await RunAsync("--plan", plan, "--shard", "0", "--out", run);

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Refused);
        _error.ToString().ShouldContain("shard 1");
        File.Exists(FullPath(run, RunLayout.ImportManifestFile)).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenACompletePlannedRun_WhenMerged_ThenNoNoteAboutUncheckedShards()
    {
        // Arrange
        string run = _temp.Sub("planned");
        string plan = await WritePlanAsync(shards: 2, CohortInfo.EngineVersion);
        await RunAsync("--plan", plan, "--shard", "0", "--out", run);
        await RunAsync("--plan", plan, "--shard", "1", "--out", run);

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        _error.ToString().ShouldBeEmpty();
        File.Exists(FullPath(run, RunLayout.ImportManifestFile)).ShouldBeTrue();
    }

    [Fact]
    public async Task GivenAPlanOfAnotherEngineVersion_WhenMerged_ThenExitThree()
    {
        // Arrange: the shards are this engine's; the run root's plan.json claims another engine version.
        string run = _temp.Sub("planned");
        string plan = await WritePlanAsync(shards: 1, CohortInfo.EngineVersion);
        await RunAsync("--plan", plan, "--shard", "0", "--out", run);
        RunPlan recorded = RunPlanJson.Parse(await File.ReadAllBytesAsync(FullPath(run, RunLayout.PlanFile)));
        await File.WriteAllBytesAsync(FullPath(run, RunLayout.PlanFile), RunPlanJson.Serialize(recorded with { EngineVersion = CohortInfo.EngineVersion - 1 }));

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Mismatch);
        _error.ToString().ShouldContain("engine version");
        File.Exists(FullPath(run, RunLayout.ImportManifestFile)).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenShardsWithoutAPlan_WhenMerged_ThenStandardErrorSaysLaterShardsCannotBeChecked()
    {
        // Arrange
        string run = _temp.Sub("unplanned");
        await RunAsync(["--patients", "6", "--shard", "0/3", "--out", run, .. ModelFlags]);
        await RunAsync(["--patients", "6", "--shard", "1/3", "--out", run, .. ModelFlags]);

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        _error.ToString().ShouldSatisfyAllConditions(
            e => e.ShouldContain($"no {RunLayout.PlanFile}"),
            e => e.ShouldContain("shards after shard 1 cannot be checked"),
            e => e.ShouldContain("patients [0, 4)"));
        _output.ToString().ShouldContain("2 shards, patients [0, 4)");
    }

    [Fact]
    public async Task GivenAWholeRun_WhenMerged_ThenTheTotalsSayOneShard()
    {
        // Arrange
        string run = _temp.Sub("whole");
        await RunAsync(["--patients", "2", "--out", run, .. ModelFlags]);

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        _output.ToString().ShouldContain("Run: 1 shard, patients [0, 2)");
    }

    [Fact]
    public async Task GivenACompressedRun_WhenMerged_ThenTheTotalsButNoImportManifest()
    {
        // Arrange
        string run = _temp.Sub("compressed");
        await RunAsync(["--patients", "4", "--shard", "0/2", "--compress", "--out", run, .. ModelFlags]);
        await RunAsync(["--patients", "4", "--shard", "1/2", "--compress", "--out", run, .. ModelFlags]);

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        File.Exists(FullPath(run, RunLayout.ImportManifestFile)).ShouldBeFalse();
        _output.ToString().ShouldContain("2 shards, patients [0, 4)");
        _output.ToString().ShouldContain($"No {RunLayout.ImportManifestFile} written");
    }

    [Fact]
    public async Task GivenADirectoryWithoutShardManifests_WhenMerged_ThenExitOne()
    {
        // Arrange
        string run = _temp.Sub("empty");
        Directory.CreateDirectory(run);

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        _error.ToString().ShouldContain("shard manifest");
        Files(run).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnUnreadableShardManifest_WhenMerged_ThenExitOneNamingIt()
    {
        // Arrange
        string run = _temp.Sub("damaged");
        await RunAsync(["--patients", "2", "--out", run, .. ModelFlags]);
        File.Delete(FullPath(run, RunLayout.ImportManifestFile));
        await File.WriteAllTextAsync(FullPath(run, RunLayout.ManifestPath(0)), "{}");

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        _error.ToString().ShouldContain(RunLayout.ManifestPath(0));
        File.Exists(FullPath(run, RunLayout.ImportManifestFile)).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAUrlPrefixThatIsNeitherAnAbsoluteUriNorACleanRelativePath_WhenMerged_ThenExitOne()
    {
        // Arrange
        string run = _temp.Sub("run");
        await RunAsync(["--patients", "1", "--out", run, .. ModelFlags]);

        // Act
        int exit = await MergeAsync("--run", run, "--url-prefix", "../run");

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        _error.ToString().ShouldContain("absolute URI");
    }

    [Fact]
    public async Task GivenARelativeUrlPrefix_WhenMerged_ThenTheInputsAreUnderIt()
    {
        // Arrange
        string run = _temp.Sub("run");
        await RunAsync(["--patients", "2", "--shard", "0/1", "--out", run, .. ModelFlags]);

        // Act
        int exit = await MergeAsync("--run", run, "--url-prefix", "import/run1");

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        ImportInputs(run).Select(input => input.Url).ShouldBe(ReadManifest(run, 0).Parts.Select(part => $"import/run1/{part.Path}"));
    }

    [Fact]
    public async Task GivenNumberedImportManifestsOfAnEarlierMerge_WhenMerged_ThenOnlyTheSingleOneIsLeft()
    {
        // Arrange
        string run = _temp.Sub("renumbered");
        await RunAsync(["--patients", "2", "--shard", "0/1", "--out", run, .. ModelFlags]);
        await File.WriteAllTextAsync(FullPath(run, "import-manifest-0001.json"), "{}");
        await File.WriteAllTextAsync(FullPath(run, "import-manifest-0003.json"), "{}");

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        Files(run).Where(path => path.StartsWith("import-manifest", StringComparison.Ordinal)).ShouldBe([RunLayout.ImportManifestFile]);
    }

    [Theory]
    [InlineData(true, ExitCodes.Refused)]
    [InlineData(false, ExitCodes.Mismatch)]
    public async Task GivenAShardWithADamagedPart_WhenMerged_ThenRefusedNamingItAndNothingWritten(bool missing, int expected)
    {
        // Arrange
        string run = _temp.Sub("damaged-part");
        await RunAsync(["--patients", "4", "--shard", "0/2", "--out", run, .. ModelFlags]);
        await RunAsync(["--patients", "4", "--shard", "1/2", "--out", run, .. ModelFlags]);
        string part = ReadManifest(run, 1).Parts[^1].Path;
        if (missing)
        {
            File.Delete(FullPath(run, part));
        }
        else
        {
            await File.AppendAllTextAsync(FullPath(run, part), "{}\n");
        }

        SortedDictionary<string, string> before = Checksums(run);

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(expected);
        _error.ToString().ShouldContain(part);
        _error.ToString().ShouldContain("shard 1");
        _output.ToString().ShouldBeEmpty();
        Checksums(run).ShouldBe(before);
    }

    [Fact]
    public async Task GivenACompressedShardMissingAPart_WhenMerged_ThenRefused()
    {
        // Arrange
        string run = _temp.Sub("compressed-missing");
        await RunAsync(["--patients", "2", "--compress", "--out", run, .. ModelFlags]);
        File.Delete(FullPath(run, ReadManifest(run, 0).Parts[0].Path));

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Refused);
        _error.ToString().ShouldContain(ReadManifest(run, 0).Parts[0].Path);
    }

    [Fact]
    public async Task GivenEveryShardIndexButOverlappingPatientRanges_WhenMerged_ThenExitThreeAndAnEarlierImportManifestIsUntouched()
    {
        // Arrange: shard 0 of a 4-patient split ([0, 2)) beside shard 1 of a 2-patient split ([1, 2)).
        string run = _temp.Sub("overlap");
        await RunAsync(["--patients", "4", "--shard", "0/2", "--out", run, .. ModelFlags]);
        await RunAsync(["--patients", "2", "--shard", "1/2", "--out", run, .. ModelFlags]);
        ReadManifest(run, 1).FirstPatient.ShouldBeLessThan(ReadManifest(run, 0).EndPatient);
        byte[] earlier = await WriteEarlierImportManifestAsync(run);

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Mismatch);
        _error.ToString().ShouldContain("not one split of one run");
        (await File.ReadAllBytesAsync(FullPath(run, RunLayout.ImportManifestFile))).ShouldBe(earlier);
    }

    [Fact]
    public async Task GivenContiguousShardsSplitOtherwiseThanThePlan_WhenMerged_ThenExitThreeAndAnEarlierImportManifestIsUntouched()
    {
        // Arrange: shards of a 3-patient split, under a plan.json that splits 4 patients in two.
        string run = _temp.Sub("resplit");
        await RunAsync(["--patients", "3", "--shard", "0/2", "--out", run, .. ModelFlags]);
        await RunAsync(["--patients", "3", "--shard", "1/2", "--out", run, .. ModelFlags]);
        ShardManifest first = ReadManifest(run, 0);
        RunPlan plan = new(4, 2, first.Seed, first.ModelHash, first.EngineVersion, CohortInfo.FlavorName, RunModel.Merged, 1_000_000);
        await File.WriteAllBytesAsync(FullPath(run, RunLayout.PlanFile), RunPlanJson.Serialize(plan));
        byte[] earlier = await WriteEarlierImportManifestAsync(run);

        // Act
        int exit = await MergeAsync("--run", run);

        // Assert
        exit.ShouldBe(ExitCodes.Mismatch, _error.ToString());
        _error.ToString().ShouldContain($"the run's {RunLayout.PlanFile} gives it");
        (await File.ReadAllBytesAsync(FullPath(run, RunLayout.ImportManifestFile))).ShouldBe(earlier);
    }

    /// <summary>Writes a stand-in import manifest at the run root, as an earlier merge would have, and returns its bytes.</summary>
    private static async Task<byte[]> WriteEarlierImportManifestAsync(string run)
    {
        byte[] earlier = "{\"resourceType\":\"Parameters\",\"parameter\":[]}\n"u8.ToArray();
        await File.WriteAllBytesAsync(FullPath(run, RunLayout.ImportManifestFile), earlier);
        return earlier;
    }

    /// <summary>Writes a plan of 4 patients of <see cref="RunModel"/> in <paramref name="shards"/> shards and returns its path.</summary>
    private async Task<string> WritePlanAsync(int shards, int engineVersion)
    {
        string plan = _temp.Sub("plan.json");
        RunPlan written = new(4, shards, Seed, RunModel.Hash, engineVersion, CohortInfo.FlavorName, RunModel.Merged, 1_000_000);
        Directory.CreateDirectory(_temp.Path);
        await File.WriteAllBytesAsync(plan, RunPlanJson.Serialize(written));
        return plan;
    }

    /// <summary>For each kind with inputs, its inputs' bytes concatenated in input order, as a digest.</summary>
    private static SortedDictionary<string, string> ReadByKind(List<(string Type, string Url)> inputs)
    {
        var byKind = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (IGrouping<string, string> kind in inputs.Select(input => new Uri(input.Url).LocalPath).GroupBy(path => Path.GetDirectoryName(path)!))
        {
            byte[] concatenated = [.. kind.SelectMany(File.ReadAllBytes)];
            string key = $"{Path.GetFileName(Path.GetDirectoryName(kind.Key))}/{Path.GetFileName(kind.Key)}";
            byKind.Add(key, $"{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(concatenated))} ({concatenated.Length} bytes)");
        }

        return byKind;
    }

    private static List<(string Type, string Url)> ImportInputs(string root)
    {
        JsonNode manifest = JsonNode.Parse(File.ReadAllText(FullPath(root, RunLayout.ImportManifestFile)))!;
        return manifest["parameter"]!.AsArray()
            .Where(p => p!["name"]!.GetValue<string>() == "input")
            .Select(p => p!["part"]!.AsArray())
            .Select(part => (part[0]!["valueCode"]!.GetValue<string>(), part[1]!["valueUri"]!.GetValue<string>()))
            .ToList();
    }

    private static async Task RunAsync(params string[] args)
    {
        using var stderr = new StringWriter();
        int exit = await RunCommand.Create(_ => null).Parse(args).InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = stderr });
        exit.ShouldBe(ExitCodes.Ok, stderr.ToString());
    }

    private Task<int> MergeAsync(params string[] args) =>
        ManifestCommand.Create().Parse(["merge", .. args]).InvokeAsync(new InvocationConfiguration { Output = _output, Error = _error });
}
