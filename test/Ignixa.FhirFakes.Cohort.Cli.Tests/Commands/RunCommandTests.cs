// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

public sealed class RunCommandTests : IDisposable
{
    private const string LabDensityPatch = """{"volumes":{"lab":{"density":0.5}}}""";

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
    public async Task GivenShardOption_WhenRun_ThenThatShardsRangeIsWritten()
    {
        // Act
        int exit = await Invoke("--patients", "7", "--shard", "1/3", "--parallelism", "2");

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        ReadManifest(Out, 1).ShouldSatisfyAllConditions(
            m => (m.FirstPatient, m.EndPatient).ShouldBe((3L, 5L)),
            m => (m.Seed, m.ModelHash).ShouldBe((42UL, DefaultModel.Hash)));
    }

    [Fact]
    public async Task GivenNoShardOrRange_WhenRun_ThenWholeRunIsShardZero()
    {
        // Act
        int exit = await Invoke("--patients", "3", "--seed", "7");

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        ReadManifest(Out, 0).ShouldSatisfyAllConditions(
            m => (m.FirstPatient, m.EndPatient).ShouldBe((0L, 3L)),
            m => m.Seed.ShouldBe(7UL));
    }

    [Fact]
    public async Task GivenShardEnvironmentVariables_WhenNoShardOption_ThenEnvironmentShardIsRun()
    {
        // Act
        int exit = await InvokeWithEnvironment(ShardEnvironment(index: "2", count: "3"), "--patients", "7");

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        ReadManifest(Out, 2).ShouldSatisfyAllConditions(m => (m.FirstPatient, m.EndPatient).ShouldBe((5L, 7L)));
    }

    [Fact]
    public async Task GivenShardOptionAndEnvironment_WhenRun_ThenOptionWins()
    {
        // Act
        int exit = await InvokeWithEnvironment(ShardEnvironment(index: "2", count: "3"), "--patients", "7", "--shard", "0/3");

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        ManifestExists(Out, 0).ShouldBeTrue();
        ManifestExists(Out, 2).ShouldBeFalse();
    }

    [Theory]
    [InlineData("1", null)]
    [InlineData(null, "3")]
    [InlineData("x", "3")]
    [InlineData("3", "3")]
    public async Task GivenIncompleteOrInvalidShardEnvironment_WhenRun_ThenErrorAndNothingWritten(string? index, string? count)
    {
        // Act
        int exit = await InvokeWithEnvironment(ShardEnvironment(index, count), "--patients", "7");

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        Files(Out).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenRange_WhenRun_ThenShardZeroCoversTheRange()
    {
        // Act
        int exit = await Invoke("--range", "2:4");

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        ReadManifest(Out, 0).ShouldSatisfyAllConditions(m => (m.FirstPatient, m.EndPatient).ShouldBe((2L, 4L)));
    }

    [Theory]
    [InlineData("--shard", "3/3")]
    [InlineData("--shard", "1/0")]
    [InlineData("--shard", "-1/3")]
    [InlineData("--shard", "x")]
    [InlineData("--shard", "1/3/5")]
    [InlineData("--range", "4:2")]
    [InlineData("--range", "-1:2")]
    [InlineData("--range", "a:b")]
    [InlineData("--range", "3")]
    [InlineData("--shard", "0/1", "--range", "0:1")]
    [InlineData("--range", "0:1", "--patients", "5")]
    [InlineData("--part-size", "lots")]
    [InlineData("--part-size", "0")]
    [InlineData("--max-bytes", "1XB")]
    [InlineData("--max-patients", "-1")]
    [InlineData("--parallelism", "0")]
    [InlineData("--patients", "-1")]
    public async Task GivenInvalidArguments_WhenRun_ThenErrorAndNothingWritten(params string[] args)
    {
        // Act
        int exit = await Invoke(args);

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        Files(Out).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenEmptyModelPatch_WhenRun_ThenDefaultModelHash()
    {
        // Act
        int exit = await Invoke("--patients", "1", "--model", WriteModel("{}"));

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        ReadManifest(Out, 0).ModelHash.ShouldBe(DefaultModel.Hash);
    }

    [Fact]
    public async Task GivenModelPatch_WhenRun_ThenLayeredOverDefault()
    {
        // Arrange
        string expected = ModelLoader.Load([ModelLoader.ReadDefaultLayer(), ModelLoader.ReadLayer("patch", """{"volumes":{"lab":{"density":0.5}}}"""u8)]).Hash;

        // Act
        int exit = await Invoke("--patients", "1", "--model", WriteModel(LabDensityPatch));

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        ReadManifest(Out, 0).ModelHash.ShouldSatisfyAllConditions(
            hash => hash.ShouldBe(expected),
            hash => hash.ShouldNotBe(DefaultModel.Hash));
    }

    [Theory]
    [InlineData("""{"modelVersion":99}""")]
    [InlineData("not json")]
    public async Task GivenInvalidModel_WhenRun_ThenErrorAndNothingWritten(string json)
    {
        // Act
        int exit = await Invoke("--patients", "1", "--model", WriteModel(json));

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        Files(Out).ShouldBeEmpty();
        _error.ToString().ShouldContain("model", Case.Insensitive);
    }

    [Fact]
    public async Task GivenMissingModelFile_WhenRun_ThenError() =>
        (await Invoke("--patients", "1", "--model", _temp.Sub("missing.json"))).ShouldBe(ExitCodes.Error);

    [Fact]
    public async Task GivenUnsupportedSinkUri_WhenRun_ThenError() =>
        (await InvokeRaw(_ => null, "--patients", "1", "--out", "https://example.org/run")).ShouldBe(ExitCodes.Error);

    [Fact]
    public async Task GivenTinyMaxBytes_WhenRun_ThenRefusedWithoutManifest()
    {
        // Act
        int exit = await Invoke("--patients", "3", "--max-bytes", "1KB");

        // Assert
        exit.ShouldBe(ExitCodes.Refused);
        ManifestExists(Out, 0).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenCompletedShard_WhenRerun_ThenSkippedAndReported()
    {
        // Arrange
        (await Invoke("--patients", "2")).ShouldBe(ExitCodes.Ok);

        // Act
        int exit = await Invoke("--patients", "2");

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        _output.ToString().ShouldContain("already complete");
        _output.ToString().ShouldContain("--part-size is not compared");
    }

    [Fact]
    public async Task GivenProgram_WhenRunHelpRequested_ThenRunVerbIsRegistered() =>
        (await Program.Main(["run", "--help"])).ShouldBe(0);

    [Fact]
    public async Task GivenWholeRun_WhenRun_ThenImportManifestListsEveryPartUnderTheRunRootFileUri()
    {
        // Act
        int exit = await Invoke("--patients", "2");

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        string prefix = new Uri(Path.GetFullPath(Out)).AbsoluteUri;
        ImportInputs().ShouldBe(ReadManifest(Out, 0).Parts.Select(part => (ResourceTypeOf(part.Kind), $"{prefix}/{part.Path}")));
    }

    [Fact]
    public async Task GivenUrlPrefix_WhenWholeRun_ThenImportManifestUsesIt()
    {
        // Act
        int exit = await Invoke("--patients", "1", "--url-prefix", "https://account.example.org/container/run/");

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        ImportInputs().Select(input => input.Url).ShouldBe(
            ReadManifest(Out, 0).Parts.Select(part => $"https://account.example.org/container/run/{part.Path}"));
    }

    [Fact]
    public async Task GivenWholeRunWritten_WhenRerun_ThenImportManifestUnchanged()
    {
        // Arrange
        (await Invoke("--patients", "2")).ShouldBe(ExitCodes.Ok);
        SortedDictionary<string, string> before = Checksums(Out);

        // Act
        int exit = await Invoke("--patients", "2");

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        Checksums(Out).ShouldBe(before);
    }

    [Fact]
    public async Task GivenCompress_WhenWholeRun_ThenNoImportManifest()
    {
        // Act
        int exit = await Invoke("--patients", "1", "--compress");

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        File.Exists(ImportManifestPath).ShouldBeFalse();
        _output.ToString().ShouldContain(RunLayout.ImportManifestFile);
    }

    [Fact]
    public async Task GivenUncompressedWholeRun_WhenForcedCompressed_ThenStaleImportManifestRemoved()
    {
        // Arrange
        (await Invoke("--patients", "1")).ShouldBe(ExitCodes.Ok);
        File.Exists(ImportManifestPath).ShouldBeTrue();

        // Act
        int exit = await Invoke("--patients", "1", "--compress", "--force");

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        File.Exists(ImportManifestPath).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenWholeRunWritten_WhenForcedRerunRefusedAtMaxPatients_ThenImportManifestKept()
    {
        // Arrange
        (await Invoke("--patients", "2")).ShouldBe(ExitCodes.Ok);
        SortedDictionary<string, string> before = Checksums(Out);

        // Act
        int exit = await Invoke("--patients", "2", "--force", "--max-patients", "0");

        // Assert
        exit.ShouldBe(ExitCodes.Refused);
        File.Exists(ImportManifestPath).ShouldBeTrue();
        Checksums(Out).ShouldBe(before);
    }

    [Fact]
    public async Task GivenWholeRunWritten_WhenForcedRerunStopsAtCap_ThenStaleImportManifestRemoved()
    {
        // Arrange
        (await Invoke("--patients", "2")).ShouldBe(ExitCodes.Ok);
        File.Exists(ImportManifestPath).ShouldBeTrue();

        // Act
        int exit = await Invoke("--patients", "2", "--force", "--max-bytes", "1KB");

        // Assert
        exit.ShouldBe(ExitCodes.Refused);
        ManifestExists(Out, 0).ShouldBeFalse();
        File.Exists(ImportManifestPath).ShouldBeFalse();
    }

    [Theory]
    [InlineData("import/run1")]
    [InlineData("import/run1/")]
    [InlineData("container")]
    public async Task GivenARelativeUrlPrefix_WhenWholeRun_ThenImportManifestUsesIt(string urlPrefix)
    {
        // Act
        int exit = await Invoke("--patients", "1", "--url-prefix", urlPrefix);

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        ImportInputs().Select(input => input.Url).ShouldBe(ReadManifest(Out, 0).Parts.Select(part => $"{urlPrefix.TrimEnd('/')}/{part.Path}"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("/runs/a")]
    [InlineData("C:/runs/a")]
    [InlineData("C:runs/a")]
    [InlineData("../run")]
    [InlineData("import/../run")]
    [InlineData("./run")]
    [InlineData("import//run")]
    [InlineData("import\\run")]
    [InlineData("import/my run")]
    public async Task GivenUrlPrefixThatIsNeitherAnAbsoluteUriNorACleanRelativePath_WhenRun_ThenErrorAndNothingWritten(string urlPrefix)
    {
        // Act
        int exit = await Invoke("--patients", "1", "--url-prefix", urlPrefix);

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        Files(Out).ShouldBeEmpty();
        _error.ToString().ShouldContain("absolute URI");
    }

    [Theory]
    [InlineData("https://account.example.org/container/run?sv=1&sig=secret")]
    [InlineData("https://account.example.org/container/run#secret")]
    [InlineData("import/run?sig=secret")]
    [InlineData("import/run#secret")]
    public async Task GivenUrlPrefixWithAQueryOrFragment_WhenRun_ThenErrorWithoutEchoingItAndNothingWritten(string urlPrefix)
    {
        // Act
        int exit = await Invoke("--patients", "1", "--url-prefix", urlPrefix);

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        Files(Out).ShouldBeEmpty();
        _error.ToString().ShouldContain("query or fragment");
        _error.ToString().ShouldNotContain("secret");
    }

    [Fact]
    public async Task GivenNumberedImportManifestsInTheRunRoot_WhenAShardIsGenerated_ThenTheWholeSetIsRemovedAndNothingElse()
    {
        // Arrange
        Directory.CreateDirectory(Out);
        string[] set = [RunLayout.ImportManifestFile, "import-manifest-0001.json", "import-manifest-0002.json", "import-manifest-0007.json", "import-manifest-10000.json"];
        string[] others = ["import-manifest-notes.json", "import-manifest-1.json", "import-manifest-0001.json.bak"];
        foreach (string file in set.Concat(others))
        {
            await File.WriteAllTextAsync(FullPath(Out, file), "{}");
        }

        // Act
        int exit = await Invoke("--patients", "2", "--shard", "0/2");

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        Files(Out).Where(path => path.StartsWith("import-manifest", StringComparison.Ordinal)).ShouldBe(others, ignoreOrder: true);
    }

    [Fact]
    public async Task GivenZeroPatients_WhenWholeRun_ThenNoImportManifestAndOutputSaysSo()
    {
        // Act
        int exit = await Invoke("--patients", "0");

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        ManifestExists(Out, 0).ShouldBeTrue();
        File.Exists(ImportManifestPath).ShouldBeFalse();
        _output.ToString().ShouldContain($"No {RunLayout.ImportManifestFile} written: the run has no parts");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task GivenACompleteShardWithADamagedPart_WhenRerun_ThenMismatchNamingItUntilForced(bool compress, bool missing)
    {
        // Arrange
        string[] args = ["--patients", "2", "--density", "chart=0.1", .. compress ? ["--compress"] : Array.Empty<string>()];
        (await Invoke(args)).ShouldBe(ExitCodes.Ok, _error.ToString());
        SortedDictionary<string, string> clean = Checksums(Out);
        string part = ReadManifest(Out, 0).Parts[^1].Path;
        Damage(FullPath(Out, part), missing);
        SortedDictionary<string, string> damaged = Checksums(Out);
        _output.GetStringBuilder().Clear();

        // Act
        int exit = await Invoke(args);

        // Assert
        exit.ShouldBe(ExitCodes.Mismatch);
        _error.ToString().ShouldContain(part);
        _error.ToString().ShouldContain("--force");
        _output.ToString().ShouldBeEmpty();
        Checksums(Out).ShouldBe(damaged);
        (await Invoke([.. args, "--force"])).ShouldBe(ExitCodes.Ok, _error.ToString());
        Checksums(Out).ShouldBe(clean);
    }

    [Fact]
    public async Task GivenRunRootWithSpaceAndHash_WhenWholeRun_ThenImportManifestUsesEscapedFileUri()
    {
        // Arrange
        string root = _temp.Sub("my run #1");

        // Act
        int exit = await InvokeRaw(_ => null, "--patients", "1", "--out", root);

        // Assert: the expected prefix is built by hand rather than with Uri, so the escaping is pinned on every OS.
        // The temp directory above the run root holds only letters, digits and separators, so only the last segment escapes.
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        string parent = Path.GetFullPath(_temp.Path).Replace('\\', '/').TrimStart('/');
        string prefix = $"file:///{parent}/my%20run%20%231";
        ImportInputs(root).Select(input => input.Url).ShouldBe(ReadManifest(root, 0).Parts.Select(part => $"{prefix}/{part.Path}"));
    }

    [Fact]
    public async Task GivenShardsOfAFlagBuiltRun_WhenRun_ThenEachWritesTheSameEffectiveModelFileAtTheRunRoot()
    {
        // Arrange
        string other = _temp.Sub("other");

        // Act
        (await Invoke("--patients", "4", "--shard", "0/2", "--density", "chart=0.1")).ShouldBe(ExitCodes.Ok, _error.ToString());
        (await InvokeRaw(_ => null, "--patients", "4", "--shard", "1/2", "--density", "chart=0.1", "--out", other)).ShouldBe(ExitCodes.Ok, _error.ToString());

        // Assert
        byte[] written = await File.ReadAllBytesAsync(FullPath(Out, RunLayout.EffectiveModelFile));
        (await File.ReadAllBytesAsync(FullPath(other, RunLayout.EffectiveModelFile))).ShouldBe(written);
        JsonObject document = JsonNode.Parse(written)!.AsObject();
        document.Select(property => property.Key).ShouldBe(["effectiveModel", "overlays"]);
        document["effectiveModel"]!["volumes"]!["chart"]!["density"]!.GetValue<double>().ShouldBe(0.1);
        document["overlays"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenTheSameEffectiveModelFile_WhenAnotherShardRuns_ThenTheFileIsLeftAlone()
    {
        // Arrange
        (await Invoke("--patients", "4", "--shard", "0/2", "--density", "chart=0.1")).ShouldBe(ExitCodes.Ok, _error.ToString());
        string file = FullPath(Out, RunLayout.EffectiveModelFile);
        DateTime stamp = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, stamp);

        // Act
        int exit = await Invoke("--patients", "4", "--shard", "1/2", "--density", "chart=0.1");

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        File.GetLastWriteTimeUtc(file).ShouldBe(stamp);
    }

    [Theory]
    [InlineData("--patients", "4", "--shard", "1/2", "--density", "chart=0.2")]
    [InlineData("--patients", "4", "--shard", "0/2", "--density", "chart=0.2", "--force")]
    public async Task GivenADifferentEffectiveModelFile_WhenRunEvenWithForce_ThenMismatchAndNothingWritten(params string[] args)
    {
        // Arrange
        (await Invoke("--patients", "4", "--shard", "0/2", "--density", "chart=0.1")).ShouldBe(ExitCodes.Ok, _error.ToString());
        SortedDictionary<string, string> before = Checksums(Out);

        // Act
        int exit = await Invoke(args);

        // Assert
        exit.ShouldBe(ExitCodes.Mismatch);
        Checksums(Out).ShouldBe(before);
        _error.ToString().ShouldContain(RunLayout.EffectiveModelFile);
    }

    [Fact]
    public async Task GivenARunWithOverlaysAndFlags_WhenRun_ThenTheEffectiveModelFileHoldsTheOverlaysAndTheCliLayer()
    {
        // Act
        int exit = await Invoke("--patients", "1", "--overlay", "septic-icu", "--density", "chart=0.1");

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        JsonObject document = JsonNode.Parse(await File.ReadAllBytesAsync(FullPath(Out, RunLayout.EffectiveModelFile)))!.AsObject();
        document.Select(property => property.Key).ShouldBe(["effectiveModel", "overlayTail", "overlays"]);
        document["overlays"]!.AsArray().Single()!["name"]!.GetValue<string>().ShouldBe("septic-icu");
        document["overlayTail"]!["volumes"]!["chart"]!["density"]!.GetValue<double>().ShouldBe(0.1);
    }

    [Theory]
    [InlineData("--patients", "4", "--shard", "1/2")]
    [InlineData("--range", "0:1")]
    public async Task GivenShardOrRange_WhenRun_ThenNoImportManifest(params string[] args)
    {
        // Act
        int exit = await Invoke(args);

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        File.Exists(ImportManifestPath).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenOutHoldsAnotherShard_WhenRangeRun_ThenMismatchAndNothingWritten()
    {
        // Arrange
        (await Invoke("--patients", "4", "--shard", "1/2")).ShouldBe(ExitCodes.Ok);
        SortedDictionary<string, string> before = Checksums(Out);

        // Act
        int exit = await Invoke("--range", "0:2");

        // Assert
        exit.ShouldBe(ExitCodes.Mismatch);
        Checksums(Out).ShouldBe(before);
        _error.ToString().ShouldContain("--out");
    }

    [Fact]
    public async Task GivenOutHoldsAnotherShardsPartsOnly_WhenRangeRun_ThenMismatchAndNothingWritten()
    {
        // Arrange: an incomplete shard 1 (parts, no manifest).
        string part = FullPath(Out, "Patient/patient/s000001-p0000.ndjson");
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        await File.WriteAllTextAsync(part, "{}\n");

        // Act
        int exit = await Invoke("--range", "0:2");

        // Assert
        exit.ShouldBe(ExitCodes.Mismatch);
        Files(Out).ShouldBe(["Patient/patient/s000001-p0000.ndjson"]);
    }

    [Fact]
    public async Task GivenOutHoldsADifferentRange_WhenRangeRunEvenWithForce_ThenMismatchAndNothingWritten()
    {
        // Arrange
        (await Invoke("--range", "0:2")).ShouldBe(ExitCodes.Ok);
        SortedDictionary<string, string> before = Checksums(Out);

        // Act
        int exit = await Invoke("--range", "2:4", "--force");

        // Assert
        exit.ShouldBe(ExitCodes.Mismatch);
        Checksums(Out).ShouldBe(before);
    }

    [Fact]
    public async Task GivenTwoFirstShardsOfDifferentModelsRacing_WhenRunConcurrently_ThenOneWinsAndTheOtherIsRefusedLeavingOnlyTheWinnersFiles()
    {
        // Act: both start on an empty run root, so both pass the read-only check before either writes.
        Task<(int Exit, string Error)> first = Task.Run(() => InvokeIsolated("--patients", "4", "--shard", "0/2", "--density", "chart=0.1", "--out", Out));
        Task<(int Exit, string Error)> second = Task.Run(() => InvokeIsolated("--patients", "4", "--shard", "1/2", "--density", "chart=0.2", "--out", Out));
        (int Exit, string Error)[] results = await Task.WhenAll(first, second);

        // Assert
        results.Select(result => result.Exit).Order().ToArray().ShouldBe([ExitCodes.Ok, ExitCodes.Mismatch], string.Join("\n", results.Select(result => result.Error)));
        int winner = results[0].Exit == ExitCodes.Ok ? 0 : 1;
        results[1 - winner].Error.ShouldContain(RunLayout.EffectiveModelFile);
        ManifestExists(Out, winner).ShouldBeTrue();
        ManifestExists(Out, 1 - winner).ShouldBeFalse();
        PartFiles(Out).ShouldBe(ReadManifest(Out, winner).Parts.Select(part => part.Path), ignoreOrder: true);
        JsonNode model = JsonNode.Parse(await File.ReadAllBytesAsync(FullPath(Out, RunLayout.EffectiveModelFile)))!;
        model["effectiveModel"]!["volumes"]!["chart"]!["density"]!.GetValue<double>().ShouldBe(winner == 0 ? 0.1 : 0.2);
    }

    [Fact]
    public async Task GivenAPartWriteAndItsCleanupBothFail_WhenRun_ThenTheShardFailureIsReportedAsIncomplete()
    {
        // Arrange: a sink whose part write fails and whose cleanup fails too, as LocalFileSink reports that pair.
        Func<RunLocation, IRunSink> createSink = location => new InterceptingSink(RunSinkFactory.Create(location))
        {
            BeforeBeginPart = path => throw new AggregateException(
                $"Writing {path} failed, and so did discarding its temp file.", new IOException("disk full"), new IOException("access denied")),
        };

        // Act
        int exit = await RunCommand.Create(_ => null, createSink)
            .Parse(["--patients", "2", "--out", Out])
            .InvokeAsync(new InvocationConfiguration { Output = _output, Error = _error });

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        _error.ToString().ShouldStartWith("Shard 0 failed and is incomplete (no manifest):");
        _error.ToString().ShouldContain("disk full");
        ManifestExists(Out, 0).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenTwoFirstShardsOfTheSameModelRacing_WhenRunConcurrently_ThenBothSucceed()
    {
        // Act
        (int Exit, string Error)[] results = await Task.WhenAll(
            Task.Run(() => InvokeIsolated("--patients", "4", "--shard", "0/2", "--density", "chart=0.1", "--out", Out)),
            Task.Run(() => InvokeIsolated("--patients", "4", "--shard", "1/2", "--density", "chart=0.1", "--out", Out)));

        // Assert
        results.ShouldAllBe(result => result.Exit == ExitCodes.Ok);
        ManifestExists(Out, 0).ShouldBeTrue();
        ManifestExists(Out, 1).ShouldBeTrue();
        Files(Out).ShouldAllBe(path => !path.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAMergedShardedRun_WhenOneShardIsRegenerated_ThenTheStaleImportManifestIsRemoved()
    {
        // Arrange
        (await Invoke("--patients", "4", "--shard", "0/2")).ShouldBe(ExitCodes.Ok);
        (await Invoke("--patients", "4", "--shard", "1/2")).ShouldBe(ExitCodes.Ok);
        (await ManifestCommand.Create().Parse(["merge", "--run", Out]).InvokeAsync(new InvocationConfiguration { Output = _output, Error = _error }))
            .ShouldBe(ExitCodes.Ok, _error.ToString());
        File.Exists(ImportManifestPath).ShouldBeTrue();

        // Act
        int exit = await Invoke("--patients", "4", "--shard", "1/2", "--force");

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        File.Exists(ImportManifestPath).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAMergedShardedRun_WhenAShardRegenerationIsRefusedUpFront_ThenTheImportManifestIsKept()
    {
        // Arrange
        (await Invoke("--patients", "4", "--shard", "0/2")).ShouldBe(ExitCodes.Ok);
        (await Invoke("--patients", "4", "--shard", "1/2")).ShouldBe(ExitCodes.Ok);
        (await ManifestCommand.Create().Parse(["merge", "--run", Out]).InvokeAsync(new InvocationConfiguration { Output = _output, Error = _error }))
            .ShouldBe(ExitCodes.Ok, _error.ToString());
        byte[] before = await File.ReadAllBytesAsync(ImportManifestPath);

        // Act
        int exit = await Invoke("--patients", "4", "--shard", "1/2", "--force", "--max-patients", "0");

        // Assert
        exit.ShouldBe(ExitCodes.Refused);
        (await File.ReadAllBytesAsync(ImportManifestPath)).ShouldBe(before);
    }

    [Fact]
    public async Task GivenTheImportManifestCannotBeWritten_WhenAWholeRunCompletes_ThenItSaysTheShardIsCompleteAndARerunWritesIt()
    {
        // Arrange: a directory where the import manifest goes, so its rename fails.
        Directory.CreateDirectory(ImportManifestPath);

        // Act
        int exit = await Invoke("--patients", "2");

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        _error.ToString().ShouldContain($"Shard 0 is complete ({RunLayout.ManifestPath(0)}), but writing {RunLayout.ImportManifestFile} failed");
        _error.ToString().ShouldNotContain("incomplete");
        ManifestExists(Out, 0).ShouldBeTrue();
        Directory.Delete(ImportManifestPath);
        (await Invoke("--patients", "2")).ShouldBe(ExitCodes.Ok, _error.ToString());
        File.Exists(ImportManifestPath).ShouldBeTrue();
    }

    [Fact]
    public async Task GivenOutHoldsAnUnreadableShardZeroManifest_WhenRangeRunWithForce_ThenMismatchAndNothingWritten()
    {
        // Arrange
        (await Invoke("--range", "0:2")).ShouldBe(ExitCodes.Ok);
        await File.WriteAllTextAsync(FullPath(Out, RunLayout.ManifestPath(0)), "not json");
        SortedDictionary<string, string> before = Checksums(Out);

        // Act
        int exit = await Invoke("--range", "2:4", "--force");

        // Assert
        exit.ShouldBe(ExitCodes.Mismatch);
        Checksums(Out).ShouldBe(before);
        _error.ToString().ShouldContain("unreadable");
    }

    [Fact]
    public async Task GivenOutHoldsTheSameRange_WhenRangeRerun_ThenSkipped()
    {
        // Arrange
        (await Invoke("--range", "2:4")).ShouldBe(ExitCodes.Ok);

        // Act
        int exit = await Invoke("--range", "2:4");

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        _output.ToString().ShouldContain("already complete");
    }

    [Fact]
    public async Task GivenLedger_WhenRun_ThenTheShardsLedgerIsWrittenBesideItsManifest()
    {
        // Act
        int exit = await Invoke("--patients", "4", "--shard", "1/2", "--ledger");

        // Assert
        exit.ShouldBe(ExitCodes.Ok, _error.ToString());
        Files(Out).Where(path => path.StartsWith('_')).ShouldBe([RunLayout.LedgerPath(1), RunLayout.ManifestPath(1)]);
        ReadLedger(Out, 1).Length.ShouldBe((int)ReadManifest(Out, 1).FaultCounts.Values.Sum());
        _output.ToString().ShouldContain(RunLayout.LedgerPath(1));
    }

    [Fact]
    public async Task GivenCompleteShardWithoutLedger_WhenRerunWithLedger_ThenRefusedWithExitTwoAndNothingWritten()
    {
        // Arrange: without its model file, a write of it would show up.
        (await Invoke("--patients", "2")).ShouldBe(ExitCodes.Ok);
        File.Delete(FullPath(Out, RunLayout.EffectiveModelFile));
        SortedDictionary<string, string> before = Checksums(Out);
        _output.GetStringBuilder().Clear();

        // Act
        int exit = await Invoke("--patients", "2", "--ledger");

        // Assert
        exit.ShouldBe(ExitCodes.Refused);
        Checksums(Out).ShouldBe(before);
        File.Exists(FullPath(Out, RunLayout.EffectiveModelFile)).ShouldBeFalse();
        _error.ToString().ShouldContain("without a fault ledger");
        _output.ToString().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("--ledger-cap", "10")]
    [InlineData("--ledger", "--ledger-cap", "-1")]
    public async Task GivenInvalidLedgerOptions_WhenRun_ThenErrorAndNothingWritten(params string[] args)
    {
        // Act
        int exit = await Invoke(["--patients", "1", .. args]);

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        Files(Out).ShouldBeEmpty();
        _error.ToString().ShouldContain("--ledger");
    }

    [Fact]
    public async Task GivenModelTheEngineRejects_WhenRun_ThenOneLineErrorAndNothingWritten()
    {
        // Act
        int exit = await Invoke("--patients", "1", "--model", WriteModel("""{"canonicals":{"patientProfile":null}}"""));

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        Files(Out).ShouldBeEmpty();
        _error.ToString().ShouldSatisfyAllConditions(
            e => e.ShouldContain("$.canonicals.patientProfile"),
            e => e.TrimEnd().ShouldNotContain("\n"));
    }

    [Fact]
    public async Task GivenCapStopsShard_WhenRun_ThenOutcomeOnStandardError()
    {
        // Act
        int exit = await Invoke("--patients", "3", "--max-bytes", "1KB");

        // Assert
        exit.ShouldBe(ExitCodes.Refused);
        _error.ToString().ShouldContain("Stopped shard 0");
        _output.ToString().ShouldNotContain("Stopped shard 0");
    }

    [Fact]
    public async Task GivenMaxPatientsRefusal_WhenRun_ThenOutcomeOnStandardError()
    {
        // Act
        int exit = await Invoke("--patients", "3", "--max-patients", "2");

        // Assert
        exit.ShouldBe(ExitCodes.Refused);
        _error.ToString().ShouldContain("Refusing shard 0");
        _output.ToString().ShouldBeEmpty();
    }

    private string ImportManifestPath => FullPath(Out, RunLayout.ImportManifestFile);

    /// <summary>Deletes a part, or cuts its last byte off.</summary>
    private static void Damage(string part, bool missing)
    {
        if (missing)
        {
            File.Delete(part);
            return;
        }

        using FileStream file = File.OpenWrite(part);
        file.SetLength(file.Length - 1);
    }

    private static string ResourceTypeOf(string kindName) =>
        ResourceKinds.All.Single(info => info.Name == kindName).ResourceType;

    private List<(string Type, string Url)> ImportInputs() => ImportInputs(Out);

    private static List<(string Type, string Url)> ImportInputs(string root)
    {
        JsonNode manifest = JsonNode.Parse(File.ReadAllText(FullPath(root, RunLayout.ImportManifestFile)))!;
        manifest["resourceType"]!.GetValue<string>().ShouldBe("Parameters");
        return manifest["parameter"]!.AsArray()
            .Where(p => p!["name"]!.GetValue<string>() == "input")
            .Select(p => p!["part"]!.AsArray())
            .Select(part => (
                Type: part[0]!["valueCode"]!.GetValue<string>(),
                Url: part[1]!["valueUri"]!.GetValue<string>()))
            .ToList();
    }

    private string Out => _temp.Sub("out");

    private static Func<string, string?> ShardEnvironment(string? index, string? count) => name => name switch
    {
        "COHORT_SHARD_INDEX" => index,
        "COHORT_SHARD_COUNT" => count,
        _ => null,
    };

    private string WriteModel(string json)
    {
        Directory.CreateDirectory(_temp.Path);
        string path = _temp.Sub($"model-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        return path;
    }

    private Task<int> Invoke(params string[] args) => InvokeWithEnvironment(_ => null, args);

    private Task<int> InvokeWithEnvironment(Func<string, string?> environment, params string[] args) =>
        InvokeRaw(environment, [.. args, "--out", Out]);

    private Task<int> InvokeRaw(Func<string, string?> environment, params string[] args) =>
        RunCommand.Create(environment).Parse(args).InvokeAsync(new InvocationConfiguration { Output = _output, Error = _error });

    // With writers of its own, so invocations can run concurrently.
    private static async Task<(int Exit, string Error)> InvokeIsolated(params string[] args)
    {
        using var error = new StringWriter();
        int exit = await RunCommand.Create(_ => null).Parse(args).InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = error });
        return (exit, error.ToString());
    }
}
