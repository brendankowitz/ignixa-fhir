// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

public sealed class ModelCommandTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task GivenNoLayers_WhenShown_ThenDefaultModelJsonAndHash()
    {
        // Act
        CliResult result = await Invoke("show");

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok);
        ModelHasher.Hash((JsonObject)JsonNode.Parse(result.Output)!).ShouldBe(DefaultModel.Hash);
        result.Error.ShouldContain(DefaultModel.Hash);
    }

    [Fact]
    public async Task GivenShownLayer_WhenUsedAsModelFile_ThenSameHash()
    {
        // Arrange
        CliResult shown = await Invoke("show", "--as-layer", "--density", "lab=0.5");
        string file = Write("shown.json", shown.Output);

        // Act
        CliResult again = await Invoke("show", "--as-layer", "--model", file);

        // Assert
        shown.Exit.ShouldBe(ExitCodes.Ok);
        again.Output.ShouldBe(shown.Output);
        again.Error.ShouldBe(shown.Error);
        shown.Error.ShouldNotContain(DefaultModel.Hash);
    }

    [Fact]
    public async Task GivenLayersThatDelete_WhenShownAsLayerAndReused_ThenSameHashAndMembersStayDeleted()
    {
        // Arrange: a deleted section, a deleted keyed entry and a deleted nested member, beside a plain change.
        string[] layers =
        [
            "--set", "volumes.edTriage=null",
            "--set", "items.diagnosis['A41.9']=null",
            "--set", "items.lab['2524-7'].referenceHigh=null",
            "--density", "lab=0.5",
        ];
        CliResult shown = await Invoke(["show", "--as-layer", .. layers]);
        CliResult plain = await Invoke(["show", .. layers]);
        string file = Write("layer.json", shown.Output);

        // Act
        EffectiveModel reloaded = await ModelFiles.LoadAsync(new FileInfo(file), cliLayer: null, CancellationToken.None);

        // Assert
        shown.Exit.ShouldBe(ExitCodes.Ok);
        shown.Error.ShouldBe(plain.Error);
        shown.Error.ShouldContain(reloaded.Hash);
        reloaded.Model.Volumes.EdTriage.ShouldBeNull();
        reloaded.Model.Items.Diagnosis.ShouldNotContainKey("A41.9");
        reloaded.Model.Items.Lab["2524-7"].ReferenceHigh.ShouldBeNull();
        reloaded.Model.Volumes.Lab!.Density.ShouldBe(0.5);
    }

    [Fact]
    public async Task GivenLayersThatDelete_WhenShownPlainAndReused_ThenTheDefaultRestoresThem()
    {
        // Arrange: documents why --as-layer exists.
        CliResult plain = await Invoke("show", "--set", "volumes.edTriage=null");
        string file = Write("plain.json", plain.Output);

        // Act
        EffectiveModel reloaded = await ModelFiles.LoadAsync(new FileInfo(file), cliLayer: null, CancellationToken.None);

        // Assert
        reloaded.Model.Volumes.EdTriage.ShouldNotBeNull();
        plain.Error.ShouldNotContain(reloaded.Hash);
    }

    [Fact]
    public async Task GivenValidLayers_WhenValidated_ThenOkWithHash()
    {
        // Act
        CliResult result = await Invoke("validate", "--model", Write("m.json", """{"volumes":{"lab":{"density":0.5}}}"""));

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok);
        result.Output.ShouldContain("valid");
        result.Output.ShouldContain(RunHarness.Patched("""{"volumes":{"lab":{"density":0.5}}}""").Hash);
    }

    [Fact]
    public async Task GivenInvalidModel_WhenValidated_ThenEachErrorOnItsOwnLineByPath()
    {
        // Act
        CliResult result = await Invoke(
            "validate",
            "--model",
            Write("m.json", """{"volumes":{"lab":{"density":-1}},"topology":{"edShare":2}}"""),
            "--set",
            "messiness.scale=-1");

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        string[] lines = result.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        lines.ShouldContain(line => line.StartsWith("$.topology.edShare: ", StringComparison.Ordinal));
        lines.ShouldContain(line => line.StartsWith("$.volumes.lab.density: ", StringComparison.Ordinal));
        lines.ShouldContain(line => line.StartsWith("$.messiness.scale: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenModelTheEngineRejects_WhenValidated_ThenErrorAtThePath()
    {
        // Act
        CliResult result = await Invoke("validate", "--set", "canonicals.patientProfile=null");

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Error.ShouldContain("$.canonicals.patientProfile: ");
    }

    [Fact]
    public async Task GivenUnreadableModelFile_WhenValidated_ThenError() =>
        (await Invoke("validate", "--model", Write("m.json", "not json"))).Exit.ShouldBe(ExitCodes.Error);

    [Fact]
    public async Task GivenSetAgainstDefault_WhenDiffed_ThenChangedPathsPrinted()
    {
        // Act
        CliResult result = await Invoke(
            "diff",
            "--set", "volumes.lab.density=0.5",
            "--set", "items.diagnosis['A41.9']=null",
            "--set", "canonicals.extra=\"http://example.org/x\"");

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok);
        result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).ShouldSatisfyAllConditions(
            lines => lines.ShouldContain("~ $.volumes.lab.density: 1 -> 0.5"),
            lines => lines.ShouldContain(line => line.StartsWith("- $.items.diagnosis['A41.9']: {", StringComparison.Ordinal)),
            lines => lines.ShouldContain("+ $.canonicals.extra: \"http://example.org/x\""),
            lines => lines.Length.ShouldBe(3));
    }

    [Fact]
    public async Task GivenBaseFile_WhenDiffed_ThenComparedAgainstIt()
    {
        // Arrange
        string baseFile = Write("base.json", """{"volumes":{"lab":{"density":0.5}}}""");

        // Act
        CliResult result = await Invoke("diff", "--base", baseFile, "--density", "lab=0.5", "--messiness", "2");

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok);
        result.Output.Trim().ShouldBe("~ $.messiness.scale: 1 -> 2");
    }

    [Fact]
    public async Task GivenNoChanges_WhenDiffed_ThenNoDifferences() =>
        (await Invoke("diff", "--set", "volumes.lab.density=1.0")).Output.Trim().ShouldBe("No differences.");

    [Fact]
    public async Task GivenOverlays_WhenShown_ThenTheModelOfAPatientEveryOverlaySelectsAndTheRunHash()
    {
        // Act
        CliResult result = await Invoke("show", "--overlay", "septic-icu", "--density", "lab=0.5");

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        JsonObject shown = (JsonObject)JsonNode.Parse(result.Output)!;
        ((double)shown["volumes"]!["chart"]!["density"]!).ShouldBe(1.4);
        ((double)shown["volumes"]!["lab"]!["density"]!).ShouldBe(0.5);
        result.Error.ShouldContain($"Model hash: {ModelHasher.Hash(shown)}");
        result.Error.ShouldContain("Run model hash");
    }

    [Fact]
    public async Task GivenOverlaysAndAsLayer_WhenShown_ThenRefusedWithNothingPrinted()
    {
        // Act
        CliResult result = await Invoke("show", "--as-layer", "--overlay", "septic-icu");

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Output.ShouldBeEmpty();
        result.Error.ShouldContain("--as-layer cannot be combined with --overlay");
    }

    [Fact]
    public async Task GivenShippedOverlays_WhenValidated_ThenValidWithTheRunHash()
    {
        // Act
        CliResult result = await Invoke("validate", "--overlay", "septic-icu", "--overlay", "icu-heavy", "--overlay", "older-adult-renal");

        // Assert
        result.Exit.ShouldBe(ExitCodes.Ok, result.Error);
        result.Output.ShouldContain("3 overlays are valid");
    }

    [Fact]
    public async Task GivenOverlayWhoseEpisodeNamesAnUnknownLab_WhenValidated_ThenErrorAtItsPath()
    {
        // Arrange
        string file = Write(
            "bad.json",
            """{"name":"bad","applies":{"fraction":1},"episodes":[{"at":"admit","condition":"A41.9","labs":[{"item":"0000-0","trajectory":"rise-then-fall","peakRatio":2}]}]}""");

        // Act
        CliResult result = await Invoke("validate", "--overlay", file);

        // Assert
        result.Exit.ShouldBe(ExitCodes.Error);
        result.Error.ShouldContain("$.episodes[0].labs[0].item");
    }

    [Fact]
    public async Task GivenProgram_WhenModelHelpRequested_ThenModelVerbIsRegistered() =>
        (await Program.Main(["model", "show", "--help"])).ShouldBe(0);

    private static async Task<CliResult> Invoke(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = await ModelCommand.Create().Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = error });
        return new CliResult(exit, output.ToString(), error.ToString());
    }

    private string Write(string name, string json)
    {
        Directory.CreateDirectory(_temp.Path);
        string path = _temp.Sub(name);
        File.WriteAllText(path, json);
        return path;
    }

    private sealed record CliResult(int Exit, string Output, string Error);
}
