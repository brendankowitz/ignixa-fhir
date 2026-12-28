// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

public sealed class PlanCommandTests : IDisposable
{
    private const string Calibration = "--calibration-patients";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task GivenTargetSize_WhenPlanned_ThenPrintsEstimateAndWritesVerifiablePlan()
    {
        // Act
        CliResult result = await Plan("--target-size", "1PB", "--size-basis", "raw", "--shard-size", "64GB", Calibration, "20", "--out", PlanPath);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        result.Output.ShouldSatisfyAllConditions(
            o => o.ShouldContain("Patients:"),
            o => o.ShouldContain("Resources:"),
            o => o.ShouldContain("LabObservation"),
            o => o.ShouldContain("Shards:"),
            o => o.ShouldContain("Core-hours:"),
            o => o.ShouldContain("Objects:"));
        RunPlan plan = RunPlanJson.Parse(await File.ReadAllBytesAsync(PlanPath));
        plan.ShouldSatisfyAllConditions(
            p => p.ModelHash.ShouldBe(DefaultModel.Hash),
            p => p.EngineVersion.ShouldBe(CohortInfo.EngineVersion),
            p => p.Flavor.ShouldBe(CohortInfo.FlavorName),
            p => p.Seed.ShouldBe(42UL),
            p => p.ShardTargetBytes.ShouldBe(64_000_000_000),
            p => p.Patients.ShouldBeGreaterThan(1_000_000),
            p => p.Shards.ShouldBeGreaterThan(1));
    }

    [Fact]
    public async Task GivenPlannedPatients_WhenPlanThenRun_ThenShardMatchesPlan()
    {
        // Arrange
        (await Plan("--patients", "3", "--seed", "7", Calibration, "3", "--out", PlanPath)).Exit.ShouldBe(ExitCodes.Ok);

        // Act
        CliResult run = await RunCli("--plan", PlanPath, "--shard", "0", "--out", Out);

        // Assert
        run.Exit.ShouldBe(ExitCodes.Ok, run.Error);
        ReadManifest(Out, 0).ShouldSatisfyAllConditions(
            m => (m.FirstPatient, m.EndPatient).ShouldBe((0L, 3L)),
            m => (m.Seed, m.ModelHash).ShouldBe((7UL, DefaultModel.Hash)));
    }

    [Fact]
    public async Task GivenSamePlanArguments_WhenPlannedTwice_ThenSamePlanBytesAndEstimate()
    {
        // Act
        CliResult first = await Plan("--target-size", "1TB", Calibration, "5", "--out", PlanPath);
        byte[] firstPlan = await File.ReadAllBytesAsync(PlanPath);
        CliResult second = await Plan("--target-size", "1TB", Calibration, "5", "--out", PlanPath);

        // Assert
        (await File.ReadAllBytesAsync(PlanPath)).ShouldBe(firstPlan);
        WithoutTiming(second.Output).ShouldBe(WithoutTiming(first.Output));
    }

    [Fact]
    public async Task GivenMultiShardPlan_WhenShardRun_ThenPlansRangeAndSeed()
    {
        // Arrange
        WritePlan(ValidPlan() with { Patients = 7, Shards = 3, Seed = 9 });

        // Act
        CliResult run = await RunCli("--plan", PlanPath, "--shard", "1", "--out", Out);

        // Assert
        run.Exit.ShouldBe(ExitCodes.Ok, run.Error);
        ReadManifest(Out, 1).ShouldSatisfyAllConditions(
            m => (m.FirstPatient, m.EndPatient).ShouldBe((3L, 5L)),
            m => m.Seed.ShouldBe(9UL));
    }

    [Fact]
    public async Task GivenPlanAndShardIndexEnvironment_WhenRun_ThenEnvironmentShardIsRun()
    {
        // Arrange
        WritePlan(ValidPlan() with { Patients = 7, Shards = 3 });

        // Act
        CliResult run = await RunCli(name => name == RunCommand.ShardIndexVariable ? "2" : null, "--plan", PlanPath, "--out", Out);

        // Assert
        run.Exit.ShouldBe(ExitCodes.Ok, run.Error);
        ReadManifest(Out, 2).ShouldSatisfyAllConditions(m => (m.FirstPatient, m.EndPatient).ShouldBe((5L, 7L)));
    }

    [Fact]
    public async Task GivenPlanHashMismatch_WhenRun_ThenExitThreeNothingWritten()
    {
        // Arrange: the model was edited after planning, so it no longer matches the recorded hash.
        RunPlan plan = ValidPlan();
        plan.EffectiveModel["volumes"]!["lab"]!["density"] = 0.37;
        WritePlan(plan);

        // Act
        CliResult result = await RunCli("--plan", PlanPath, "--shard", "0", "--out", Out);

        // Assert
        result.ShouldSatisfyAllConditions(
            r => r.Exit.ShouldBe(ExitCodes.Mismatch),
            r => r.Files.ShouldBeEmpty(),
            r => r.Error.ShouldContain("hash"));
    }

    [Fact]
    public async Task GivenPlanEngineVersionMismatch_WhenRun_ThenExitThree()
    {
        // Arrange
        WritePlan(ValidPlan() with { EngineVersion = CohortInfo.EngineVersion - 1 });

        // Act
        CliResult result = await RunCli("--plan", PlanPath, "--shard", "0", "--out", Out);

        // Assert
        result.ShouldSatisfyAllConditions(
            r => r.Exit.ShouldBe(ExitCodes.Mismatch),
            r => r.Files.ShouldBeEmpty(),
            r => r.Error.ShouldContain("engine version"));
    }

    [Fact]
    public async Task GivenPlanFlavorMismatch_WhenRun_ThenExitThreeNothingWritten()
    {
        // Arrange
        WritePlan(ValidPlan() with { Flavor = "outpatient" });

        // Act
        CliResult result = await RunCli("--plan", PlanPath, "--shard", "0", "--out", Out);

        // Assert
        result.ShouldSatisfyAllConditions(r => r.Exit.ShouldBe(ExitCodes.Mismatch), r => r.Files.ShouldBeEmpty());
    }

    [Theory]
    [InlineData("--seed", "1")]
    [InlineData("--patients", "5")]
    [InlineData("--range", "0:1")]
    [InlineData("--shard", "0/2")]
    [InlineData("--shard", "3")]
    [InlineData("--shard", "x")]
    public async Task GivenPlanWithConflictingOrInvalidArguments_WhenRun_ThenErrorNothingWritten(string option, string value)
    {
        // Arrange
        WritePlan(ValidPlan() with { Patients = 7, Shards = 3 });
        string[] shard = option == "--shard" ? [] : ["--shard", "0"];

        // Act
        CliResult result = await RunCli(["--plan", PlanPath, .. shard, option, value, "--out", Out]);

        // Assert
        result.ShouldSatisfyAllConditions(r => r.Exit.ShouldBe(ExitCodes.Error), r => r.Files.ShouldBeEmpty());
    }

    [Fact]
    public async Task GivenPlanWithModelOption_WhenRun_ThenErrorNothingWritten()
    {
        // Arrange
        WritePlan(ValidPlan());
        await File.WriteAllTextAsync(_temp.Sub("model.json"), "{}");

        // Act
        CliResult result = await RunCli("--plan", PlanPath, "--shard", "0", "--model", _temp.Sub("model.json"), "--out", Out);

        // Assert
        result.ShouldSatisfyAllConditions(r => r.Exit.ShouldBe(ExitCodes.Error), r => r.Files.ShouldBeEmpty());
    }

    [Theory]
    [InlineData("--set", "volumes.lab.density=0.5")]
    [InlineData("--density", "lab=0.5")]
    [InlineData("--fidelity", "labs=correlated")]
    [InlineData("--messiness", "2")]
    public async Task GivenPlanWithModelLayerFlag_WhenRun_ThenErrorNothingWritten(string option, string value)
    {
        // Arrange
        WritePlan(ValidPlan());

        // Act
        CliResult result = await RunCli("--plan", PlanPath, "--shard", "0", option, value, "--out", Out);

        // Assert
        result.ShouldSatisfyAllConditions(
            r => r.Exit.ShouldBe(ExitCodes.Error),
            r => r.Files.ShouldBeEmpty(),
            r => r.Error.ShouldContain(option));
    }

    [Fact]
    public async Task GivenModelLayerFlags_WhenPlanned_ThenPlanCarriesTheEffectiveModel()
    {
        // Arrange
        string expected = Patched("""{"volumes":{"lab":{"density":0.5}},"messiness":{"scale":2}}""").Hash;

        // Act
        CliResult result = await Plan("--patients", "3", Calibration, "2", "--density", "lab=0.5", "--messiness", "2", "--out", PlanPath);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        RunPlan plan = RunPlanJson.Parse(await File.ReadAllBytesAsync(PlanPath));
        plan.ModelHash.ShouldBe(expected);
        ModelHasher.Hash(plan.EffectiveModel).ShouldBe(expected);
    }

    [Fact]
    public async Task GivenPlanWithoutShardIndex_WhenRun_ThenErrorNothingWritten()
    {
        // Arrange
        WritePlan(ValidPlan());

        // Act
        CliResult result = await RunCli("--plan", PlanPath, "--out", Out);

        // Assert
        result.ShouldSatisfyAllConditions(r => r.Exit.ShouldBe(ExitCodes.Error), r => r.Files.ShouldBeEmpty());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    public async Task GivenUnreadablePlan_WhenRun_ThenErrorNothingWritten(string content)
    {
        // Arrange
        Directory.CreateDirectory(_temp.Path);
        await File.WriteAllTextAsync(PlanPath, content);

        // Act
        CliResult result = await RunCli("--plan", PlanPath, "--shard", "0", "--out", Out);

        // Assert
        result.ShouldSatisfyAllConditions(r => r.Exit.ShouldBe(ExitCodes.Error), r => r.Files.ShouldBeEmpty());
    }

    [Fact]
    public async Task GivenMissingPlanFile_WhenRun_ThenError() =>
        (await RunCli("--plan", PlanPath, "--shard", "0", "--out", Out)).Exit.ShouldBe(ExitCodes.Error);

    [Fact]
    public async Task GivenPlanWhoseModelTheEngineRejects_WhenRun_ThenOneLineErrorNothingWritten()
    {
        // Arrange: hash-consistent, loads, but lacks a canonical the engine needs.
        JsonObject model = DefaultModel.Merged;
        model["canonicals"]!.AsObject().Remove("patientProfile");
        WritePlan(ValidPlan() with { EffectiveModel = model, ModelHash = ModelHasher.Hash(model) });

        // Act
        CliResult result = await RunCli("--plan", PlanPath, "--shard", "0", "--out", Out);

        // Assert
        result.ShouldSatisfyAllConditions(
            r => r.Exit.ShouldBe(ExitCodes.Error),
            r => r.Files.ShouldBeEmpty(),
            r => r.Error.ShouldContain("patientProfile"),
            r => r.Error.TrimEnd().ShouldNotContain("\n"));
    }

    [Theory]
    [InlineData("--patients", "10", "--target-size", "1TB")]
    [InlineData("--calibration-patients", "5")]
    [InlineData("--patients", "10", "--cores", "4", "--deadline", "24")]
    [InlineData("--target-size", "1TB", "--size-basis", "gzip")]
    [InlineData("--target-size", "lots")]
    [InlineData("--patients", "-1")]
    [InlineData("--patients", "10", "--cores", "0")]
    [InlineData("--patients", "10", "--deadline", "0")]
    [InlineData("--patients", "10", "--mbps-per-core", "0")]
    [InlineData("--patients", "10", "--compression-ratio", "0")]
    [InlineData("--patients", "10", "--shard-size", "0")]
    [InlineData("--patients", "10", "--calibration-patients", "0")]
    public async Task GivenInvalidPlanArguments_WhenPlanned_ThenErrorAndNoPlanFile(params string[] args)
    {
        // Act
        CliResult result = await Plan([.. args, "--out", PlanPath]);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        File.Exists(PlanPath).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenATargetSizeBelowOnePatient_WhenPlanned_ThenErrorSayingSoAndNoPlanFile()
    {
        // Act
        CliResult result = await Plan("--target-size", "1KB", Calibration, "2", "--out", PlanPath);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Error.ShouldContain("--target-size");
        result.Error.ShouldContain("smaller than one patient");
        result.Output.ShouldBeEmpty();
        File.Exists(PlanPath).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenPlan_WhenInvoked_ThenControlReturnsBeforeItsWorkIsDoneSoCtrlCIsHandled()
    {
        // Arrange
        using var output = new CallerReturnedWriter();

        // Act
        Task<int> plan = PlanCommand.Create()
            .Parse(["--patients", "10", Calibration, "1"])
            .InvokeAsync(new InvocationConfiguration { Output = output, Error = TextWriter.Null });
        output.CallerReturned();

        // Assert
        (await plan).ShouldBe(ExitCodes.Ok);
        output.WroteAfterReturn.ShouldBe(true);
    }

    [Fact]
    public async Task GivenInvalidModel_WhenPlanned_ThenErrorAndNoPlanFile()
    {
        // Arrange
        Directory.CreateDirectory(_temp.Path);
        await File.WriteAllTextAsync(_temp.Sub("model.json"), """{"modelVersion":99}""");

        // Act
        CliResult result = await Plan("--patients", "10", "--model", _temp.Sub("model.json"), Calibration, "2", "--out", PlanPath);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Error.ShouldContain("model", Case.Insensitive);
        File.Exists(PlanPath).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenCores_WhenPlanned_ThenWallClockPrinted() =>
        (await Plan("--patients", "1000", "--cores", "8", Calibration, "2")).Output.ShouldContain("Wall clock on 8 cores:");

    [Fact]
    public async Task GivenDeadline_WhenPlanned_ThenCoresForDeadlinePrinted() =>
        (await Plan("--patients", "1000", "--deadline", "24", Calibration, "2")).Output.ShouldContain("Cores for a 24-hour deadline:");

    [Fact]
    public async Task GivenOneCalibrationPatient_WhenPlanned_ThenHeavyTailWarningPrinted() =>
        (await Plan("--patients", "1000", Calibration, "1")).Output.ShouldContain("Warning: heavy tail");

    [Fact]
    public async Task GivenNoOut_WhenPlanned_ThenNothingWritten()
    {
        // Act
        CliResult result = await Plan("--patients", "10", Calibration, "2");

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok);
        Directory.Exists(_temp.Path).ShouldBeFalse();
    }

    [Theory]
    [InlineData("64GB", "80GB")]
    [InlineData("1234567891", "1.55GB")]
    [InlineData("1.5GiB", "2.02GB")]
    [InlineData("2000000001", "2.51GB")]
    public async Task GivenShardTargetAboveShardEstimate_WhenPlanPrinted_ThenMaxBytesIsTargetWithHeadroom(string shardSize, string maxBytes)
    {
        // Act: one shard of 1,000 patients is far below each target.
        CliResult result = await Plan("--patients", "1000", "--shard-size", shardSize, Calibration, "2", "--out", PlanPath);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        RunPlan plan = RunPlanJson.Parse(await File.ReadAllBytesAsync(PlanPath));
        (long first, long end) = ShardMath.Range(plan.Patients, plan.Shards, 0);
        result.Output.ShouldContain($"run --plan <plan> --shard i --out <run> --max-patients {end - first} --max-bytes {maxBytes}");
        ByteSize.Parse(maxBytes).ShouldBeGreaterThanOrEqualTo(plan.ShardTargetBytes * 5 / 4);
    }

    [Fact]
    public async Task GivenShardTargetBelowOnePatient_WhenPlanPrinted_ThenMaxBytesCoversThePatientWithHeadroom()
    {
        // Act: a 999-byte target puts one patient in each shard, far above the target.
        CliResult result = await Plan("--patients", "1000", "--shard-size", "999", Calibration, "2", "--out", PlanPath);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        CalibrationResult calibration = CalibrationRun.Measure(CohortEngine.Create(DefaultModel, new EngineOptions(42)), 2);
        decimal bytesPerPatient = (decimal)calibration.ByKind.Values.Sum(totals => totals.Bytes) / calibration.Patients;
        decimal facilityBytes = calibration.FacilityByKind.Values.Sum(totals => totals.Bytes);
        Match printed = Regex.Match(result.Output, @"--max-patients (\d+) --max-bytes (\S+)");
        printed.Success.ShouldBeTrue(result.Output);
        printed.Groups[1].Value.ShouldBe("1");

        // Shard 0 owns facility 0, so its cap covers the patient and the facility's reference resources.
        facilityBytes.ShouldBeGreaterThan(0);
        ((decimal)ByteSize.Parse(printed.Groups[2].Value)).ShouldBeGreaterThanOrEqualTo((bytesPerPatient + facilityBytes) * 1.25m);
    }

    [Fact]
    public async Task GivenOneMillionPatients_WhenPlanPrinted_ThenOrganizationsAreExactlyTheFacilities()
    {
        // Act: two calibration patients are a tiny share of a 5,000-patient facility.
        CliResult result = await Plan("--patients", "1000000", Calibration, "2");

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        Regex.IsMatch(result.Output, @"^\s+Organization\s+200\s+[\d,]+\r?$", RegexOptions.Multiline).ShouldBeTrue(result.Output);
    }

    [Fact]
    public async Task GivenPlan_WhenShardRun_ThenPlanCopiedToRunRoot()
    {
        // Arrange
        RunPlan plan = ValidPlan() with { Patients = 7, Shards = 3 };
        WritePlan(plan);

        // Act
        CliResult run = await RunCli("--plan", PlanPath, "--shard", "1", "--out", Out);

        // Assert
        run.Exit.ShouldBe(ExitCodes.Ok, run.Error);
        (await File.ReadAllBytesAsync(FullPath(Out, RunLayout.PlanFile))).ShouldBe(RunPlanJson.Serialize(plan));
    }

    [Fact]
    public async Task GivenRunRootHoldsTheSamePlan_WhenAnotherShardRun_ThenPlanUnchangedAndShardWritten()
    {
        // Arrange
        WritePlan(ValidPlan() with { Patients = 7, Shards = 3 });
        (await RunCli("--plan", PlanPath, "--shard", "0", "--out", Out)).Exit.ShouldBe(ExitCodes.Ok);
        byte[] before = await File.ReadAllBytesAsync(FullPath(Out, RunLayout.PlanFile));

        // Act
        CliResult run = await RunCli("--plan", PlanPath, "--shard", "2", "--out", Out);

        // Assert
        run.Exit.ShouldBe(ExitCodes.Ok, run.Error);
        (await File.ReadAllBytesAsync(FullPath(Out, RunLayout.PlanFile))).ShouldBe(before);
        ManifestExists(Out, 2).ShouldBeTrue();
    }

    [Fact]
    public async Task GivenRunRootHoldsADifferentPlan_WhenShardRun_ThenExitThreeNothingWritten()
    {
        // Arrange
        Directory.CreateDirectory(Out);
        byte[] other = RunPlanJson.Serialize(ValidPlan() with { Patients = 7, Shards = 3, Seed = 10 });
        await File.WriteAllBytesAsync(FullPath(Out, RunLayout.PlanFile), other);
        WritePlan(ValidPlan() with { Patients = 7, Shards = 3 });

        // Act
        CliResult result = await RunCli("--plan", PlanPath, "--shard", "0", "--out", Out);

        // Assert
        result.ShouldSatisfyAllConditions(
            r => r.Exit.ShouldBe(ExitCodes.Mismatch),
            r => r.Files.ShouldBe([RunLayout.PlanFile]),
            r => r.Error.ShouldContain(RunLayout.PlanFile));
        (await File.ReadAllBytesAsync(FullPath(Out, RunLayout.PlanFile))).ShouldBe(other);
    }

    [Fact]
    public async Task GivenRunRootHoldsADifferentShardIdentity_WhenPlanShardRun_ThenExitThreeAndNoPlanWritten()
    {
        // Arrange: shard 0 of the same split, but written with another seed and no plan.
        (await RunCli("--patients", "7", "--shard", "0/3", "--seed", "5", "--out", Out)).Exit.ShouldBe(ExitCodes.Ok);
        SortedDictionary<string, string> before = Checksums(Out);
        WritePlan(ValidPlan() with { Patients = 7, Shards = 3 });

        // Act
        CliResult result = await RunCli("--plan", PlanPath, "--shard", "0", "--out", Out);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Mismatch);
        File.Exists(FullPath(Out, RunLayout.PlanFile)).ShouldBeFalse();
        Checksums(Out).ShouldBe(before);
    }

    [Fact]
    public async Task GivenAnotherRunsModelWinsTheRaceAfterPreflight_WhenPlanShardRun_ThenExitThreeAndOnlyTheWinnersModelRemains()
    {
        // Arrange: the run root is empty at preflight; another run with a different model creates its model file just
        // before this run claims its own, as a racing first shard would.
        byte[] winnersModel = """{"winner":"another model"}"""u8.ToArray();
        WritePlan(ValidPlan() with { Patients = 7, Shards = 3 });
        Func<RunLocation, IRunSink> createSink = location => new InterceptingSink(RunSinkFactory.Create(location))
        {
            BeforeWriteSmallFile = path =>
            {
                if (path == RunLayout.EffectiveModelFile && !File.Exists(FullPath(Out, path)))
                {
                    Directory.CreateDirectory(Out);
                    File.WriteAllBytes(FullPath(Out, path), winnersModel);
                }
            },
        };

        // Act
        CliResult result = await Invoke(RunCommand.Create(_ => null, createSink), Out, ["--plan", PlanPath, "--shard", "0", "--out", Out]);

        // Assert
        result.ShouldSatisfyAllConditions(
            r => r.Exit.ShouldBe(ExitCodes.Mismatch, r.Error),
            r => r.Files.ShouldBe([RunLayout.EffectiveModelFile]),
            r => r.Error.ShouldContain(RunLayout.EffectiveModelFile),
            r => r.Error.ShouldContain("Nothing was written"));
        (await File.ReadAllBytesAsync(FullPath(Out, RunLayout.EffectiveModelFile))).ShouldBe(winnersModel);
    }

    [Fact]
    public async Task GivenAnotherPlanOfTheSameModelWinsThePlanRace_WhenPlanShardRun_ThenExitThreeAndTheRunRootIsTheWinnersAlone()
    {
        // Arrange: another plan of the same model (another seed) creates plan.json just before this run claims it. The
        // model file this run created is then byte for byte the one the winner's run records.
        RunPlan plan = ValidPlan() with { Patients = 7, Shards = 3 };
        byte[] winnersPlan = RunPlanJson.Serialize(plan with { Seed = 10 });
        WritePlan(plan);
        Func<RunLocation, IRunSink> createSink = location => new InterceptingSink(RunSinkFactory.Create(location))
        {
            BeforeWriteSmallFile = path =>
            {
                if (path == RunLayout.PlanFile && !File.Exists(FullPath(Out, path)))
                {
                    Directory.CreateDirectory(Out);
                    File.WriteAllBytes(FullPath(Out, path), winnersPlan);
                }
            },
        };
        CliResult winnersRun = await Invoke(RunCommand.Create(_ => null), _temp.Sub("winner"), ["--plan", PlanPath, "--shard", "0", "--out", _temp.Sub("winner")]);
        winnersRun.Exit.ShouldBe(ExitCodes.Ok, winnersRun.Error);

        // Act
        CliResult result = await Invoke(RunCommand.Create(_ => null, createSink), Out, ["--plan", PlanPath, "--shard", "0", "--out", Out]);

        // Assert
        result.ShouldSatisfyAllConditions(
            r => r.Exit.ShouldBe(ExitCodes.Mismatch, r.Error),
            r => r.Files.ShouldBe([RunLayout.EffectiveModelFile, RunLayout.PlanFile], ignoreOrder: true),
            r => r.Error.ShouldContain(RunLayout.PlanFile));
        (await File.ReadAllBytesAsync(FullPath(Out, RunLayout.PlanFile))).ShouldBe(winnersPlan);
        (await File.ReadAllBytesAsync(FullPath(Out, RunLayout.EffectiveModelFile)))
            .ShouldBe(await File.ReadAllBytesAsync(FullPath(_temp.Sub("winner"), RunLayout.EffectiveModelFile)));
    }

    [Fact]
    public async Task GivenPlanShardOverMaxPatients_WhenRun_ThenRefusedAndNothingWritten()
    {
        // Arrange
        WritePlan(ValidPlan() with { Patients = 7, Shards = 3 });

        // Act
        CliResult result = await RunCli("--plan", PlanPath, "--shard", "0", "--max-patients", "2", "--out", Out);

        // Assert
        result.ShouldSatisfyAllConditions(r => r.Exit.ShouldBe(ExitCodes.Refused), r => r.Files.ShouldBeEmpty());
    }

    [Fact]
    public async Task GivenOverlays_WhenPlannedThenRun_ThenThePlanCarriesThemAndTheShardEqualsADirectOverlayRun()
    {
        // Arrange
        string[] layers = ["--overlay", "septic-icu", "--overlay", "icu-heavy", "--density", "chart=0.1"];
        string direct = _temp.Sub("direct");
        CliResult planned = await Plan(["--patients", "12", Calibration, "3", .. layers, "--out", PlanPath]);

        // Act
        CliResult run = await RunCli("--plan", PlanPath, "--shard", "0", "--out", Out);
        CliResult directRun = await Invoke(RunCommand.Create(_ => null), direct, ["--patients", "12", .. layers, "--out", direct]);

        // Assert
        planned.Exit.ShouldBe(ExitCodes.Ok, planned.Error);
        run.Exit.ShouldBe(ExitCodes.Ok, run.Error);
        directRun.Exit.ShouldBe(ExitCodes.Ok, directRun.Error);
        RunPlan plan = RunPlanJson.Parse(await File.ReadAllBytesAsync(PlanPath));
        plan.Overlays.Select(overlay => (string)overlay["name"]!).ShouldBe(["septic-icu", "icu-heavy"]);
        ((double)plan.OverlayTail!["volumes"]!["chart"]!["density"]!).ShouldBe(0.1);
        plan.ModelHash.ShouldBe(OverlaySelector.RunHash(plan.EffectiveModel, plan.Overlays, plan.OverlayTail));
        plan.ModelHash.ShouldNotBe(ModelHasher.Hash(plan.EffectiveModel));
        ReadManifest(Out, 0).ModelHash.ShouldBe(plan.ModelHash);
        ReadManifest(direct, 0).ModelHash.ShouldBe(plan.ModelHash);
        ConcatenatedByKind(Out).ShouldBe(ConcatenatedByKind(direct));
    }

    [Fact]
    public async Task GivenPlanWithAnEditedOverlay_WhenRun_ThenExitThreeNothingWritten()
    {
        // Arrange
        (await Plan("--patients", "3", Calibration, "2", "--overlay", "septic-icu", "--out", PlanPath)).Exit.ShouldBe(ExitCodes.Ok);
        RunPlan plan = RunPlanJson.Parse(await File.ReadAllBytesAsync(PlanPath));
        JsonObject edited = plan.Overlays[0].DeepClone().AsObject();
        edited["applies"]!["fraction"] = 0.5;
        WritePlan(plan with { Overlays = [edited] });

        // Act
        CliResult result = await RunCli("--plan", PlanPath, "--shard", "0", "--out", Out);

        // Assert
        result.ShouldSatisfyAllConditions(r => r.Exit.ShouldBe(ExitCodes.Mismatch), r => r.Files.ShouldBeEmpty());
    }

    [Fact]
    public async Task GivenPlanAndOverlay_WhenRun_ThenErrorNothingWritten()
    {
        // Arrange
        WritePlan(ValidPlan());

        // Act
        CliResult result = await RunCli("--plan", PlanPath, "--shard", "0", "--overlay", "septic-icu", "--out", Out);

        // Assert
        result.ShouldSatisfyAllConditions(r => r.Exit.ShouldBe(ExitCodes.Error), r => r.Files.ShouldBeEmpty(), r => r.Error.ShouldContain("--overlay"));
    }

    [Fact]
    public async Task GivenProgram_WhenPlanHelpRequested_ThenPlanVerbIsRegistered() =>
        (await Program.Main(["plan", "--help"])).ShouldBe(0);

    private string Out => _temp.Sub("out");

    private string PlanPath => _temp.Sub("plan.json");

    private static RunPlan ValidPlan() => new(
        Patients: 2,
        Shards: 1,
        Seed: 42,
        ModelHash: DefaultModel.Hash,
        EngineVersion: CohortInfo.EngineVersion,
        Flavor: CohortInfo.FlavorName,
        EffectiveModel: DefaultModel.Merged,
        ShardTargetBytes: 64_000_000_000);

    /// <summary>Drops the line that reports measured throughput, the only output that depends on timing.</summary>
    private static string WithoutTiming(string output) =>
        string.Join('\n', output.Split('\n').Where(line => !line.Contains("measured", StringComparison.Ordinal)));

    private void WritePlan(RunPlan plan)
    {
        Directory.CreateDirectory(_temp.Path);
        File.WriteAllBytes(PlanPath, RunPlanJson.Serialize(plan));
    }

    private static async Task<CliResult> Invoke(Command command, string root, string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = await command.Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = error });
        return new CliResult(exit, Files(root), output.ToString(), error.ToString());
    }

    private Task<CliResult> Plan(params string[] args) => Invoke(PlanCommand.Create(), _temp.Path, args);

    private Task<CliResult> RunCli(params string[] args) => RunCli(_ => null, args);

    private Task<CliResult> RunCli(Func<string, string?> environment, params string[] args) => Invoke(RunCommand.Create(environment), Out, args);

    private sealed record CliResult(int Exit, string[] Files, string Output, string Error);
}
