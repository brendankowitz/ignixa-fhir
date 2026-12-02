// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

public sealed class ModelLayerOptionsTests : IDisposable
{
    private static readonly string[] VolumeGroups = [.. ModelValidator.DensityGroups];

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task GivenNoLayerFlags_WhenLoaded_ThenShippedDefaultModel() =>
        (await Load()).Hash.ShouldBe(DefaultModel.Hash);

    [Fact]
    public async Task GivenSetWithNumber_WhenLoaded_ThenValueSet() =>
        (await Load("--set", "volumes.lab.density=0.5")).Model.Volumes.Lab!.Density.ShouldBe(0.5);

    [Fact]
    public async Task GivenSetInEqualsSyntax_WhenLoaded_ThenValueSet() =>
        (await Load("--set=volumes.lab.density=0.5")).Model.Volumes.Lab!.Density.ShouldBe(0.5);

    [Theory]
    [InlineData("items.diagnosis['A41.9'].weight=0")]
    [InlineData("items.diagnosis[\"A41.9\"].weight=0")]
    [InlineData("$.items.diagnosis['A41.9'].weight=0")]
    public async Task GivenSetWithBracketedKey_WhenLoaded_ThenThatEntrySet(string set) =>
        (await Load("--set", set)).Model.Items.Diagnosis["A41.9"].Weight.ShouldBe(0);

    [Fact]
    public async Task GivenSetWithString_WhenLoaded_ThenValueSet() =>
        (await Load("--set", "canonicals.patientProfile=\"http://example.org/p\"")).Model.Canonicals["patientProfile"].ShouldBe("http://example.org/p");

    [Fact]
    public async Task GivenSetWithObject_WhenLoaded_ThenMergedIntoTheSection()
    {
        // Act
        EffectiveModel model = await Load("--set", "volumes.lab={\"density\":0.25}");

        // Assert
        model.Model.Volumes.Lab!.Density.ShouldBe(0.25);
        model.Hash.ShouldBe(Patched("""{"volumes":{"lab":{"density":0.25}}}""").Hash);
    }

    [Fact]
    public async Task GivenSetNull_WhenLoaded_ThenMemberDeleted() =>
        (await Load("--set", "volumes.edTriage=null")).Model.Volumes.EdTriage.ShouldBeNull();

    [Theory]
    [InlineData("volumes.lab.density=abc", "volumes.lab.density")]
    [InlineData("volumes.lab.density={", "volumes.lab.density")]
    [InlineData("volumes.lab.density=", "volumes.lab.density")]
    [InlineData("items.diagnosis['A41.9'].weight='0'", "items.diagnosis['A41.9'].weight")]
    [InlineData("volumes.lab={\"density\":1,\"density\":2}", "volumes.lab")]
    public async Task GivenSetWithInvalidJson_WhenParsed_ThenErrorNamesPath(string set, string path) =>
        (await LoadFailure("--set", set)).ShouldSatisfyAllConditions(
            message => message.ShouldContain($"--set {path}"),
            message => message.ShouldContain("JSON"));

    [Theory]
    [InlineData("volumes.lab.density")]
    [InlineData("=1")]
    [InlineData("volumes..lab=1")]
    [InlineData("volumes.lab.=1")]
    [InlineData("items.diagnosis['A41.9.weight=0")]
    [InlineData("items.diagnosis['A41.9'.weight=0")]
    [InlineData("items.diagnosis[A41.9].weight=0")]
    [InlineData("items.diagnosis['A41.9']weight=0")]
    [InlineData("$=1")]
    public async Task GivenSetWithInvalidPath_WhenParsed_ThenErrorNamesTheArgument(string set) =>
        (await LoadFailure("--set", set)).ShouldContain($"--set {set}");

    [Fact]
    public async Task GivenSetToUnknownMember_WhenLoaded_ThenErrorAtItsPath() =>
        (await LoadFailure("--set", "volumes.lab.densty=1")).ShouldContain("$.volumes.lab.densty");

    [Fact]
    public async Task GivenDensity_WhenLoaded_ThenGroupDensitySet() =>
        (await Load("--density", "chart=0.1")).Model.Volumes.Chart!.Density.ShouldBe(0.1);

    [Theory]
    [InlineData("hospital-encounter=0")]
    [InlineData("Patient=0")]
    [InlineData("labSpecimen=0")]
    [InlineData("Chart=0")]
    public async Task GivenDensityOnEncounterKind_WhenParsed_ThenRejectedWithValidList(string density) =>
        (await LoadFailure("--density", density)).ShouldSatisfyAllConditions(
            message => message.ShouldContain($"--density {density}"),
            message => message.ShouldContain(string.Join(", ", VolumeGroups)));

    [Theory]
    [InlineData("chart")]
    [InlineData("chart=")]
    [InlineData("chart=x")]
    [InlineData("chart=1,5")]
    [InlineData("=1")]
    public async Task GivenDensityWithoutNumericFactor_WhenParsed_ThenError(string density) =>
        (await LoadFailure("--density", density)).ShouldContain($"--density {density}");

    [Fact]
    public async Task GivenNegativeDensity_WhenLoaded_ThenValidationErrorAtTheDensity() =>
        (await LoadFailure("--density", "lab=-1")).ShouldContain("$.volumes.lab.density");

    [Fact]
    public async Task GivenDensityAtThousand_WhenLoaded_ThenValueSet() =>
        (await Load("--density", "lab=1000")).Model.Volumes.Lab!.Density.ShouldBe(1000);

    [Fact]
    public async Task GivenHugeDensity_WhenRun_ThenErrorAtTheDensityAndNothingWritten()
    {
        // Arrange
        using var error = new StringWriter();
        string root = _temp.Sub("out");

        // Act
        int exit = await RunCommand.Create(_ => null)
            .Parse(["--patients", "2", "--density", "lab=1e9", "--out", root])
            .InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = error });

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        Files(root).ShouldBeEmpty();
        error.ToString().ShouldContain("$.volumes.lab.density");
    }

    [Fact]
    public async Task GivenMessiness_WhenLoaded_ThenScaleSet() =>
        (await Load("--messiness", "3")).Model.Messiness.Scale.ShouldBe(3);

    [Theory]
    [InlineData("lots")]
    [InlineData("NaN")]
    public async Task GivenNonNumericMessiness_WhenParsed_ThenError(string scale) =>
        (await LoadFailure("--messiness", scale)).ShouldContain("--messiness");

    [Theory]
    [InlineData("labs=correlated", "correlated", "independent")]
    [InlineData("charting=baseline", "independent", "baseline")]
    public async Task GivenFidelity_WhenLoaded_ThenTierSet(string fidelity, string labs, string charting) =>
        (await Load("--fidelity", fidelity)).Model.Fidelity.ShouldSatisfyAllConditions(
            f => f.Labs.ShouldBe(labs),
            f => f.Charting.ShouldBe(charting));

    [Fact]
    public async Task GivenFidelityOnUnknownProvider_WhenParsed_ThenRejectedWithValidList() =>
        (await LoadFailure("--fidelity", "microbiology=correlated")).ShouldContain("charting, labs");

    [Fact]
    public async Task GivenUnknownFidelityTier_WhenLoaded_ThenValidationErrorAtTheTier() =>
        (await LoadFailure("--fidelity", "labs=perfect")).ShouldContain("$.fidelity.labs");

    [Theory]
    [InlineData(new[] { "--density", "chart=0.5", "--set", "volumes.chart.density=2" }, 2.0)]
    [InlineData(new[] { "--set", "volumes.chart.density=2", "--density", "chart=0.5" }, 0.5)]
    [InlineData(new[] { "--density", "chart=0.5", "--density", "chart=0.25" }, 0.25)]
    [InlineData(new[] { "--set", "volumes.chart={\"density\":3}", "--set", "volumes.chart.density=4" }, 4.0)]
    public async Task GivenFlagsTouchingOnePath_WhenLoaded_ThenLastGivenWins(string[] args, double density) =>
        (await Load(args)).Model.Volumes.Chart!.Density.ShouldBe(density);

    [Fact]
    public async Task GivenObjectSetAfterMemberSet_WhenLoaded_ThenBothApply()
    {
        // Act: applying the two flags one after the other keeps the earlier member.
        EffectiveModel model = await Load("--set", "messiness.scale=2", "--set", "messiness={\"faults\":{}}");

        // Assert
        model.Model.Messiness.Scale.ShouldBe(2);
    }

    [Fact]
    public async Task GivenWriteBeneathAnEarlierDeletion_WhenParsed_ThenErrorNamesBothFlags() =>
        (await LoadFailure("--set", "volumes.edTriage=null", "--set", "volumes.edTriage.density=1")).ShouldContain("volumes.edTriage");

    [Fact]
    public async Task GivenModelFileAndFlags_WhenLoaded_ThenFlagsLayeredOverTheFile()
    {
        // Arrange
        string model = Write("model.json", """{"volumes":{"lab":{"density":0.5},"chart":{"density":0.5}}}""");

        // Act
        EffectiveModel loaded = await Load("--density", "lab=2", "--model", model);

        // Assert
        loaded.Model.Volumes.Lab!.Density.ShouldBe(2);
        loaded.Model.Volumes.Chart!.Density.ShouldBe(0.5);
    }

    [Fact]
    public async Task GivenEquivalentFileAndFlags_WhenLoaded_ThenSameHash()
    {
        // Arrange
        string model = Write("model.json", """{"volumes":{"lab":{"density":0.5}},"messiness":{"scale":3}}""");

        // Act / Assert
        (await Load("--density", "lab=0.5", "--messiness", "3")).Hash.ShouldBe((await Load("--model", model)).Hash);
    }

    [Fact]
    public async Task GivenDensityOnEncounterKind_WhenRun_ThenErrorAndNothingWritten()
    {
        // Arrange
        using var error = new StringWriter();
        string root = _temp.Sub("out");

        // Act
        int exit = await RunCommand.Create(_ => null)
            .Parse(["--patients", "1", "--density", "hospital-encounter=0", "--out", root])
            .InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = error });

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        Files(root).ShouldBeEmpty();
        error.ToString().ShouldContain(string.Join(", ", VolumeGroups));
    }

    [Fact]
    public async Task GivenChartDensityZero_WhenRun_ThenNoChartObservations()
    {
        // Arrange
        string root = _temp.Sub("out");

        // Act
        int exit = await RunCommand.Create(_ => null)
            .Parse(["--patients", "20", "--density", "chart=0", "--out", root])
            .InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = TextWriter.Null });

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        ReadManifest(root, 0).Kinds.ShouldSatisfyAllConditions(
            kinds => kinds[nameof(ResourceKind.IcuChartObservation)].Resources.ShouldBe(0),
            kinds => kinds[nameof(ResourceKind.IcuEncounter)].Resources.ShouldBeGreaterThan(0));
    }

    [Fact]
    public async Task GivenShippedOverlayName_WhenRunModelLoaded_ThenItAppliesUnderTheCliLayer()
    {
        // Act
        OverlaySelector run = await LoadRun("--overlay", "septic-icu", "--overlay", "icu-heavy", "--density", "lab=0.5");

        // Assert
        run.Overlays.Select(overlay => overlay.Name).ShouldBe(["septic-icu", "icu-heavy"]);
        run.Base.Hash.ShouldBe(Patched("""{"volumes":{"lab":{"density":0.5}}}""").Hash);
        run.ModelFor(1).Model.Volumes.Chart!.Density.ShouldBe(1.4);
        run.ModelFor(3).Model.Volumes.Chart!.Density.ShouldBe(2);
        run.ModelFor(3).Model.Volumes.Lab!.Density.ShouldBe(0.5);
        run.Hash.ShouldNotBe(run.Base.Hash);
    }

    [Fact]
    public async Task GivenOverlayFile_WhenRunModelLoaded_ThenTheFileIsRead()
    {
        // Arrange
        string file = Write("mine.json", """{"name":"mine","applies":{"fraction":1},"patch":{"volumes":{"lab":{"density":2}}}}""");

        // Act
        OverlaySelector run = await LoadRun("--overlay", file);

        // Assert
        run.Overlays.Single().Name.ShouldBe("mine");
        run.ModelFor(1).Model.Volumes.Lab!.Density.ShouldBe(2);
    }

    [Fact]
    public async Task GivenUnknownOverlayName_WhenRunModelLoaded_ThenErrorListsTheShippedOverlays() =>
        (await LoadRunFailure("--overlay", "pediatric-shift")).ShouldSatisfyAllConditions(
            message => message.ShouldContain("--overlay pediatric-shift"),
            message => message.ShouldContain("septic-icu"));

    [Fact]
    public async Task GivenInvalidOverlayFile_WhenRunModelLoaded_ThenErrorNamesTheOverlayAndPath()
    {
        // Arrange
        string file = Write("bad.json", """{"name":"bad","applies":{"fraction":0.5,"when":{"ward":true}}}""");

        // Act
        string message = await LoadRunFailure("--overlay", file);

        // Assert
        message.ShouldContain("$.applies.when.ward");
        message.ShouldContain(file);
    }

    [Fact]
    public void GivenCommandWithoutOverlays_WhenOverlayGiven_ThenParseError()
    {
        // Arrange
        var layers = new ModelLayerOptions();
        var command = new Command("test");
        layers.AddTo(command);

        // Act
        ParseResult parse = command.Parse(["--overlay", "septic-icu"]);

        // Assert
        parse.Errors.ShouldNotBeEmpty();
    }

    private static async Task<EffectiveModel> Load(params string[] args)
    {
        var layers = new ModelLayerOptions();
        var command = new Command("test");
        layers.AddTo(command);
        ParseResult parse = command.Parse(args);
        parse.Errors.ShouldBeEmpty();
        return await layers.LoadAsync(parse, CancellationToken.None);
    }

    private static async Task<string> LoadFailure(params string[] args)
    {
        CommandFailedException failure = await Should.ThrowAsync<CommandFailedException>(() => Load(args));
        failure.ExitCode.ShouldBe(ExitCodes.Error);
        return failure.Message;
    }

    private static async Task<OverlaySelector> LoadRun(params string[] args)
    {
        var layers = new ModelLayerOptions(overlays: true);
        var command = new Command("test");
        layers.AddTo(command);
        ParseResult parse = command.Parse(args);
        parse.Errors.ShouldBeEmpty();
        return await layers.LoadRunAsync(parse, CancellationToken.None);
    }

    private static async Task<string> LoadRunFailure(params string[] args)
    {
        CommandFailedException failure = await Should.ThrowAsync<CommandFailedException>(() => LoadRun(args));
        failure.ExitCode.ShouldBe(ExitCodes.Error);
        return failure.Message;
    }

    private string Write(string name, string json)
    {
        Directory.CreateDirectory(_temp.Path);
        string path = _temp.Sub(name);
        File.WriteAllText(path, json);
        return path;
    }
}
