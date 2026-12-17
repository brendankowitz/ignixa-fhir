// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

/// <summary>
/// <c>explain</c> regenerates one resource's patient from the run's (model, seed) and lists the faults applied to that
/// resource. The runs are made once for the class (<see cref="Runs"/>): a two-shard run with ledgers from options, and a
/// one-shard run from a plan.
/// </summary>
public sealed class ExplainCommandTests(ExplainCommandTests.Runs runs) : IClassFixture<ExplainCommandTests.Runs>, IDisposable
{
    private const ulong Seed = 42;

    // The model of the options run, as flags both run and explain take.
    private static readonly string[] ModelFlags = ["--density", "chart=0.1"];

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task GivenTwentyFaultedIds_WhenExplained_ThenEachAgreesWithTheLedger()
    {
        // Arrange: 20 ids spread evenly over the ledgers, in ledger order.
        IReadOnlyList<(string Kind, string Id, string Fault)> ledger = runs.ShardedLedger;
        string[] ids = [.. ledger.Select(line => line.Id).Distinct(StringComparer.Ordinal)];
        ids.Length.ShouldBeGreaterThan(100);
        string[] sample = [.. Enumerable.Range(0, 20).Select(i => ids[i * ids.Length / 20])];

        foreach (string id in sample)
        {
            // Act
            ExplainResult result = await Explain(["--run", runs.Sharded, "--id", id, .. ModelFlags]);

            // Assert
            result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
            (string Kind, string Id, string Fault)[] faults = [.. ledger.Where(line => line.Id == id)];
            result.Field("Kind").ShouldBe(faults[0].Kind);
            result.Field("Faults").ShouldBe(string.Join(", ", faults.Select(line => line.Fault)));
            (string patientId, long index) = result.Patient();
            CohortEngine.PatientId(Seed, index).ShouldBe(patientId);
            ShardManifest shard = RunHarness.ReadManifest(runs.Sharded, int.Parse(result.Field("Shard"), CultureInfo.InvariantCulture));
            index.ShouldBeInRange(shard.FirstPatient, shard.EndPatient - 1);
        }

        // The output is a pure function of the run and the id.
        (await Explain(["--run", runs.Sharded, "--id", sample[0], .. ModelFlags])).Output
            .ShouldBe((await Explain(["--run", runs.Sharded, "--id", sample[0], .. ModelFlags])).Output);
    }

    [Fact]
    public async Task GivenAPatientId_WhenExplained_ThenItIsThatPatientWithNoFault()
    {
        // Arrange
        string id = CohortEngine.PatientId(Seed, 13);

        // Act
        ExplainResult result = await Explain(["--run", runs.Sharded, "--id", id, .. ModelFlags]);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        result.Field("Resource").ShouldBe($"Patient/{id}");
        result.Field("Kind").ShouldBe("Patient");
        result.Field("Shard").ShouldBe("1");
        result.Patient().ShouldBe((id, 13L));
        result.Field("Faults").ShouldBe("none");
    }

    [Fact]
    public async Task GivenAnExactDuplicatesCopy_WhenExplained_ThenItCarriesItsOriginalsFaultsAndTheDuplicate()
    {
        // Arrange
        IReadOnlyList<(string Kind, string Id, string Fault)> ledger = runs.ShardedLedger;
        string copy = ledger.First(line => line.Fault == "ExactDuplicate").Id;

        // Act
        ExplainResult result = await Explain(["--run", runs.Sharded, "--id", copy, .. ModelFlags]);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        result.Field("Faults").Split(", ").ShouldContain("ExactDuplicate");
        result.Field("Faults").ShouldBe(string.Join(", ", ledger.Where(line => line.Id == copy).Select(line => line.Fault)));
    }

    [Fact]
    public async Task GivenAFacilityReferenceResource_WhenExplained_ThenItBelongsToNoPatientAndCarriesNoFault()
    {
        // Arrange
        string part = RunHarness.FullPath(runs.Sharded, RunLayout.PartPath(ResourceKind.Organization, 0, 0, compressed: false));
        string id = (string)JsonNode.Parse((await File.ReadAllLinesAsync(part))[0])!["id"]!;

        // Act
        ExplainResult result = await Explain(["--run", runs.Sharded, "--id", id, .. ModelFlags]);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        result.Field("Kind").ShouldBe("Organization");
        result.Field("Patient").ShouldBe("none (facility reference data)");
        result.Field("Faults").ShouldBe("none");
    }

    [Fact]
    public async Task GivenAnIdNotInTheRun_WhenExplained_ThenExitOne()
    {
        // Act
        ExplainResult result = await Explain(["--run", runs.Sharded, "--id", "no-such-id", .. ModelFlags]);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Error.ShouldContain("no-such-id");
        result.Output.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("not an id")]
    [InlineData("bad/id")]
    public async Task GivenAnIdThatIsNotAFhirId_WhenExplained_ThenExitOneSayingSo(string id)
    {
        // Act
        ExplainResult result = await Explain(["--run", runs.Sharded, "--id", id, .. ModelFlags]);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Error.ShouldContain($"'{id}' is not a FHIR id");
        result.Error.ShouldNotContain("searched");
    }

    [Fact]
    public async Task GivenAPartLineWhoseIdTheModelNeverProduces_WhenExplained_ThenRefusedWithExitThreeInsteadOfClaimingNoFaults()
    {
        // Arrange: a copy of the run whose first lab observation's id was edited.
        string run = _temp.Sub("tampered");
        CopyDirectory(runs.Sharded, run);
        string part = RunHarness.FullPath(run, RunLayout.PartPath(ResourceKind.LabObservation, 0, 0, compressed: false));
        string[] lines = await File.ReadAllLinesAsync(part);
        string original = (string)JsonNode.Parse(lines[0])!["id"]!;
        lines[0] = lines[0].Replace($"\"id\":\"{original}\"", "\"id\":\"tampered-1\"", StringComparison.Ordinal);
        await File.WriteAllTextAsync(part, string.Concat(lines.Select(line => line + "\n")));

        // Act
        ExplainResult result = await Explain(["--run", run, "--id", "tampered-1", .. ModelFlags]);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Mismatch, result.Error);
        result.Error.ShouldContain("the run's parts disagree with its model");
        result.Output.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenACorruptPartLineHoldingTheId_WhenExplained_ThenExitOneNamingThePartAndLine()
    {
        // Arrange: a copy of the run whose first lab observation line is cut short after its id.
        string run = _temp.Sub("corrupt");
        CopyDirectory(runs.Sharded, run);
        string relative = RunLayout.PartPath(ResourceKind.LabObservation, 0, 0, compressed: false);
        string part = RunHarness.FullPath(run, relative);
        string[] lines = await File.ReadAllLinesAsync(part);
        string id = (string)JsonNode.Parse(lines[0])!["id"]!;
        lines[0] = lines[0][..(lines[0].IndexOf($"\"id\":\"{id}\"", StringComparison.Ordinal) + id.Length + 7)];
        await File.WriteAllTextAsync(part, string.Concat(lines.Select(line => line + "\n")));

        // Act
        ExplainResult result = await Explain(["--run", run, "--id", id, .. ModelFlags]);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Error.ShouldContain($"Line 1 of the part {relative} is not valid JSON");
        result.Error.ShouldNotContain("   at ");
    }

    [Fact]
    public async Task GivenAModelOtherThanTheRuns_WhenExplained_ThenRefusedWithExitThree()
    {
        // Act
        ExplainResult result = await Explain(["--run", runs.Sharded, "--id", CohortEngine.PatientId(Seed, 0), "--density", "chart=0.2"]);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Mismatch);
        result.Error.ShouldContain("model hash");
        result.Output.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenARunBuiltFromFlags_WhenExplainedWithoutAModel_ThenTheRunsEffectiveModelIsUsed()
    {
        // Arrange
        (string Kind, string Id, string Fault) faulted = runs.ShardedLedger[runs.ShardedLedger.Count / 2];

        // Act
        ExplainResult result = await Explain("--run", runs.Sharded, "--id", faulted.Id);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        result.Field("Faults").ShouldBe(string.Join(", ", runs.ShardedLedger.Where(line => line.Id == faulted.Id).Select(line => line.Fault)));
    }

    [Fact]
    public async Task GivenARunWithoutItsEffectiveModelFile_WhenExplainedWithoutAModel_ThenTheShippedDefaultIsUsedAndRefused()
    {
        // Arrange: a run written before run recorded its model.
        string run = _temp.Sub("no-model-file");
        CopyDirectory(runs.Sharded, run);
        File.Delete(Path.Combine(run, RunLayout.EffectiveModelFile));

        // Act
        ExplainResult result = await Explain("--run", run, "--id", CohortEngine.PatientId(Seed, 0));

        // Assert
        result.Exit.ShouldBe(ExitCodes.Mismatch);
        result.Error.ShouldContain("shipped default model");
    }

    [Fact]
    public async Task GivenARunWhoseEffectiveModelFileWasEdited_WhenExplainedWithoutAModel_ThenRefusedWithExitThree()
    {
        // Arrange
        string run = _temp.Sub("edited-model-file");
        CopyDirectory(runs.Sharded, run);
        string file = Path.Combine(run, RunLayout.EffectiveModelFile);
        JsonObject document = JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject();
        document["effectiveModel"]!["volumes"]!["chart"]!["density"] = 0.3;
        await File.WriteAllTextAsync(file, document.ToJsonString());

        // Act
        ExplainResult result = await Explain("--run", run, "--id", CohortEngine.PatientId(Seed, 0));

        // Assert
        result.Exit.ShouldBe(ExitCodes.Mismatch);
        result.Error.ShouldContain(RunLayout.EffectiveModelFile);
    }

    [Fact]
    public async Task GivenARunWhoseEffectiveModelFileIsNotARunModel_WhenExplainedWithoutAModel_ThenExitOne()
    {
        // Arrange
        string run = _temp.Sub("bad-model-file");
        CopyDirectory(runs.Sharded, run);
        await File.WriteAllTextAsync(Path.Combine(run, RunLayout.EffectiveModelFile), """{"effectiveModel":[]}""");

        // Act
        ExplainResult result = await Explain("--run", run, "--id", CohortEngine.PatientId(Seed, 0));

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Error.ShouldContain(RunLayout.EffectiveModelFile);
    }

    [Fact]
    public async Task GivenAManifestOfAnotherEngineVersion_WhenExplained_ThenRefusedWithExitThree()
    {
        // Arrange
        string run = _temp.Sub("old-engine");
        CopyDirectory(runs.Sharded, run);
        string manifest = RunHarness.FullPath(run, RunLayout.ManifestPath(1));
        ShardManifest old = ShardManifestJson.Parse(await File.ReadAllBytesAsync(manifest)) with { EngineVersion = CohortInfo.EngineVersion - 1 };
        await File.WriteAllBytesAsync(manifest, ShardManifestJson.Serialize(old));

        // Act
        ExplainResult result = await Explain(["--run", run, "--id", CohortEngine.PatientId(Seed, 0), .. ModelFlags]);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Mismatch);
        result.Error.ShouldContain("engine version");
    }

    [Fact]
    public async Task GivenARunFromAPlan_WhenExplainedWithoutAModel_ThenTheRunsPlanJsonIsUsed()
    {
        // Arrange: without the run's effective model file, the plan.json beside it is the model.
        string run = _temp.Sub("planned-without-model-file");
        CopyDirectory(runs.Planned, run);
        File.Delete(Path.Combine(run, RunLayout.EffectiveModelFile));

        // Act
        ExplainResult result = await Explain("--run", run, "--id", CohortEngine.PatientId(Seed, 1));

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        result.Patient().Index.ShouldBe(1);
    }

    [Fact]
    public async Task GivenThePlan_WhenExplained_ThenItIsTheModel()
    {
        // Act
        ExplainResult result = await Explain("--run", runs.Planned, "--id", CohortEngine.PatientId(Seed, 0), "--plan", runs.PlanFile);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        result.Patient().Index.ShouldBe(0);
    }

    [Fact]
    public async Task GivenPlanAndModelFlags_WhenExplained_ThenExitOne()
    {
        // Act
        ExplainResult result = await Explain(["--run", runs.Planned, "--id", CohortEngine.PatientId(Seed, 0), "--plan", runs.PlanFile, .. ModelFlags]);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Error.ShouldContain("--plan");
    }

    [Fact]
    public async Task GivenADirectoryWithoutShardManifests_WhenExplained_ThenExitOne()
    {
        // Arrange
        Directory.CreateDirectory(_temp.Path);

        // Act
        ExplainResult result = await Explain("--run", _temp.Path, "--id", "x");

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Error.ShouldContain("shard manifest");
    }

    [Fact]
    public async Task GivenARunWithOverlays_WhenExplainedWithTheSameOverlays_ThenFaultsAgreeWithTheLedgerAndWithoutThemRefused()
    {
        // Arrange
        string run = _temp.Sub("overlays");
        string[] flags = ["--overlay", "septic-icu", "--overlay", "icu-heavy", .. ModelFlags];
        using (var stderr = new StringWriter())
        {
            int exit = await RunCommand.Create(_ => null)
                .Parse(["--patients", "12", "--ledger", "--out", run, .. flags])
                .InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = stderr });
            exit.ShouldBe(ExitCodes.Ok, stderr.ToString());
        }

        (string Kind, string Id, string Fault)[] ledger = RunHarness.ReadLedger(run, 0);
        string[] ids = [.. ledger.Select(line => line.Id).Distinct(StringComparer.Ordinal)];
        string[] sample = [.. Enumerable.Range(0, 8).Select(i => ids[i * ids.Length / 8])];

        foreach (string id in sample)
        {
            // Act
            ExplainResult result = await Explain(["--run", run, "--id", id, .. flags]);

            // Assert
            result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
            result.Field("Faults").ShouldBe(string.Join(", ", ledger.Where(line => line.Id == id).Select(line => line.Fault)));
        }

        (await Explain(["--run", run, "--id", sample[0], .. ModelFlags])).Exit.ShouldBe(ExitCodes.Mismatch);
        ExplainResult withoutFlags = await Explain("--run", run, "--id", sample[^1]);
        withoutFlags.Exit.ShouldBe(ExitCodes.Ok, withoutFlags.Error);
        withoutFlags.Field("Faults").ShouldBe(string.Join(", ", ledger.Where(line => line.Id == sample[^1]).Select(line => line.Fault)));
    }

    private static async Task<ExplainResult> Explain(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exit = await ExplainCommand.Create().Parse(args).InvokeAsync(new InvocationConfiguration { Output = stdout, Error = stderr });
        return new ExplainResult(exit, stdout.ToString(), stderr.ToString());
    }

    private static void CopyDirectory(string source, string destination)
    {
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    /// <summary>The runs, made once for the class.</summary>
    public sealed class Runs : IAsyncLifetime, IDisposable
    {
        private readonly TempDirectory _temp = new();

        /// <summary>Patients [0, 20) of the model of <see cref="ModelFlags"/> in two shards, each with its ledger.</summary>
        public string Sharded => _temp.Sub("sharded");

        /// <summary>Both shards' ledger lines, shard 0's first.</summary>
        public IReadOnlyList<(string Kind, string Id, string Fault)> ShardedLedger { get; private set; } = [];

        /// <summary>The run of <see cref="PlanFile"/>, which holds a copy of the plan at its root.</summary>
        public string Planned => _temp.Sub("planned");

        public string PlanFile => _temp.Sub("plan.json");

        public async Task InitializeAsync()
        {
            for (int shard = 0; shard < 2; shard++)
            {
                await InvokeAsync(RunCommand.Create(_ => null), ["--patients", "20", "--shard", $"{shard}/2", "--ledger", "--out", Sharded, .. ModelFlags]);
            }

            ShardedLedger = [.. RunHarness.ReadLedger(Sharded, 0), .. RunHarness.ReadLedger(Sharded, 1)];
            await InvokeAsync(PlanCommand.Create(), ["--patients", "2", "--calibration-patients", "2", "--out", PlanFile, .. ModelFlags]);
            await InvokeAsync(RunCommand.Create(_ => null), ["--plan", PlanFile, "--shard", "0", "--out", Planned]);
        }

        public Task DisposeAsync() => Task.CompletedTask;

        public void Dispose() => _temp.Dispose();

        private static async Task InvokeAsync(Command command, string[] args)
        {
            using var stderr = new StringWriter();
            int exit = await command.Parse(args).InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = stderr });
            if (exit != ExitCodes.Ok)
            {
                throw new InvalidOperationException($"{command.Name} exited {exit}: {stderr}");
            }
        }
    }

    /// <summary>An <c>explain</c> invocation's exit code and output.</summary>
    private sealed record ExplainResult(int Exit, string Output, string Error)
    {
        /// <summary>The value of the output line <c>&lt;name&gt;: &lt;value&gt;</c>.</summary>
        public string Field(string name) =>
            Output.Split('\n').Single(line => line.StartsWith(name + ": ", StringComparison.Ordinal))[(name.Length + 2)..].TrimEnd('\r');

        /// <summary>The <c>Patient: Patient/&lt;id&gt; (index &lt;i&gt;)</c> line.</summary>
        public (string Id, long Index) Patient()
        {
            string[] parts = Field("Patient").Split(' ');
            parts.Length.ShouldBe(3, Output);
            return (parts[0]["Patient/".Length..], long.Parse(parts[2].TrimEnd(')'), CultureInfo.InvariantCulture));
        }
    }
}
