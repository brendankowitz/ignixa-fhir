// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cli.Commands;
using Ignixa.FhirFakes.EdgeCases;
using Ignixa.FhirFakes.Generation;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Generated;
using Ignixa.Tests.Shared;
using Shouldly;

namespace Ignixa.FhirFakes.Cli.Tests;

[Collection(CliExitCodeGroup.Name)]
public class ReproducibleGenerationCommandTests
{
    [Fact]
    public void GivenNoReferenceTime_WhenParsingClock_ThenReferenceClockIsUsed()
    {
        // Act
        var parsed = GenerationCliOptions.TryParseClock(null, out var clock, out var error);

        // Assert
        parsed.ShouldBeTrue();
        error.ShouldBeNull();
        clock.GetUtcNow().ShouldBe(FakeClock.ReferenceTime);
    }

    [Theory]
    [InlineData("2030-06-15T08:30:00Z")]
    [InlineData("2030-06-15T10:30:00+02:00")]
    [InlineData("2030-06-15T08:30:00")]
    public void GivenIso8601ReferenceTime_WhenParsingClock_ThenClockIsFixedAtThatInstant(string value)
    {
        // Act
        var parsed = GenerationCliOptions.TryParseClock(value, out var clock, out _);

        // Assert
        parsed.ShouldBeTrue();
        clock.GetUtcNow().ShouldBe(new DateTimeOffset(2030, 6, 15, 8, 30, 0, TimeSpan.Zero));
    }

    [Fact]
    public void GivenMalformedReferenceTime_WhenParsingClock_ThenParsingFailsWithMessage()
    {
        // Act
        var parsed = GenerationCliOptions.TryParseClock("next tuesday", out _, out var error);

        // Assert
        parsed.ShouldBeFalse();
        error.ShouldNotBeNull();
        error.ShouldContain("--reference-time");
    }

    [Theory]
    [InlineData("08:30:00")]
    [InlineData("08:30")]
    [InlineData("")]
    [InlineData("June 15, 2030")]
    [InlineData("2030-06-15T08:30:00.Z")]
    [InlineData("2030-06-15T08:30+1:00")]
    [InlineData(" 2030-06-15")]
    public void GivenReferenceTimeWithoutIsoDate_WhenParsingClock_ThenParsingFails(string value)
    {
        // Act
        var parsed = GenerationCliOptions.TryParseClock(value, out _, out var error);

        // Assert
        parsed.ShouldBeFalse();
        error.ShouldNotBeNull();
    }

    [Fact]
    public void GivenDateOnlyReferenceTime_WhenParsingClock_ThenClockIsUtcMidnight()
    {
        // Act
        var parsed = GenerationCliOptions.TryParseClock("2030-06-15", out var clock, out _);

        // Assert
        parsed.ShouldBeTrue();
        clock.GetUtcNow().ShouldBe(new DateTimeOffset(2030, 6, 15, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task GivenDifferentReferenceTimes_WhenRunningPopulation_ThenFileNamesDiffer()
    {
        // Act
        var first = await RunAsync(PopulationCommand.Create(new R4CoreSchemaProvider(), "r4"), "--count", "1", "--from", "Texas", "--ndjson");
        var second = await RunAsync(
            PopulationCommand.Create(new R4CoreSchemaProvider(), "r4"), "--count", "1", "--from", "Texas", "--ndjson", "--reference-time", "2030-06-15");

        // Assert
        AssertSucceeded(first);
        AssertSucceeded(second);
        first.Files.Keys.ShouldAllBe(name => name.Contains("-seed0.", StringComparison.Ordinal));
        second.Files.Keys.ShouldAllBe(name => name.Contains("-seed0-at20300615T000000Z.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenDifferentParameters_WhenRunningScenario_ThenFileNamesDiffer()
    {
        // Act
        var first = await RunAsync(ScenarioCommand.Create(new R4CoreSchemaProvider(), "r4"), "DiabeticPatient", "--param", "age=60");
        var second = await RunAsync(ScenarioCommand.Create(new R4CoreSchemaProvider(), "r4"), "DiabeticPatient", "--param", "age=70");

        // Assert
        AssertSucceeded(first);
        AssertSucceeded(second);
        first.Files.Keys.Single().ShouldNotBe(second.Files.Keys.Single());
    }

    [Fact]
    public async Task GivenSameSeedAndDifferentReferenceTimes_WhenRunningResource_ThenFileNamesDiffer()
    {
        // Act
        var first = await RunAsync(ResourceCommand.Create(new R4CoreSchemaProvider(), "r4"), "Patient", "--seed", "7");
        var second = await RunAsync(
            ResourceCommand.Create(new R4CoreSchemaProvider(), "r4"), "Patient", "--seed", "7", "--reference-time", "2030-06-15");

        // Assert
        AssertSucceeded(first);
        AssertSucceeded(second);
        second.Files.Keys.Single().ShouldBe(first.Files.Keys.Single().Replace(".json", "-at20300615T000000Z.json", StringComparison.Ordinal));
    }


    [Theory]
    [InlineData]
    [InlineData("--firstname", "Ada", "--surname", "Lovelace", "--from", "Boston")]
    public async Task GivenSameSeedAndPatientOptions_WhenRunningPatientAndObservations_ThenEachObservationSubjectIsThatPatientAndIdsDiffer(params string[] patientOptions)
    {
        // Act
        var patient = await RunAsync(ResourceCommand.Create(new R4CoreSchemaProvider(), "r4"), ["Patient", "--seed", "7", .. patientOptions]);
        var heartRate = await RunAsync(ResourceCommand.Create(new R4CoreSchemaProvider(), "r4"), ["Observation", "HeartRate", "--seed", "7", .. patientOptions]);
        var bodyHeight = await RunAsync(ResourceCommand.Create(new R4CoreSchemaProvider(), "r4"), ["Observation", "BodyHeight", "--seed", "7", .. patientOptions]);

        // Assert
        AssertSucceeded(patient);
        AssertSucceeded(heartRate);
        AssertSucceeded(bodyHeight);
        string patientId = ParseJson(patient.Files.Values.Single())["id"]!.GetValue<string>();
        JsonNode heartRateObservation = ParseJson(heartRate.Files.Values.Single());
        JsonNode bodyHeightObservation = ParseJson(bodyHeight.Files.Values.Single());
        heartRateObservation["subject"]!["reference"]!.GetValue<string>().ShouldBe($"Patient/{patientId}");
        bodyHeightObservation["subject"]!["reference"]!.GetValue<string>().ShouldBe($"Patient/{patientId}");
        heartRateObservation["id"]!.GetValue<string>().ShouldNotBe(bodyHeightObservation["id"]!.GetValue<string>());
    }

    [Fact]
    public void GivenResourceWithoutId_WhenNamingItsOutput_ThenThrowsNamingTheResourceType()
    {
        // Arrange
        var resource = new ResourceJsonNode(new JsonObject { ["resourceType"] = "Observation" });

        // Act
        var exception = Should.Throw<InvalidOperationException>(
            () => ResourceCommand.OutputPath("out", "r4", "observation-HeartRate", resource, FakeClock.Reference));

        // Assert
        exception.Message.ShouldContain("Observation");
    }

    [Fact]
    public async Task GivenAnotherRunsManifest_WhenUnseededRunHasNoEdgeCases_ThenTheManifestIsKeptAndTheRunFails()
    {
        // Arrange
        Environment.ExitCode = 0;
        using var outDir = new TempDirectory("fhir-fakes-tests");
        Directory.CreateDirectory(outDir.Path);
        var resourcePath = Path.Combine(outDir.Path, "r4-patient-x.json");
        var manifestPath = Path.Combine(outDir.Path, "r4-patient-x.manifest.json");
        await File.WriteAllTextAsync(manifestPath, "other run");

        // Act
        await ResourceCommand.ReportManifestAsync(resourcePath, manifest: null, replaceExisting: false, CancellationToken.None);

        // Assert
        (await File.ReadAllTextAsync(manifestPath)).ShouldBe("other run");
        Environment.ExitCode.ShouldBe(1);
    }

    [Fact]
    public async Task GivenAnotherRunsManifest_WhenUnseededRunWritesItsManifest_ThenTheManifestIsKeptAndTheRunFails()
    {
        // Arrange
        Environment.ExitCode = 0;
        using var outDir = new TempDirectory("fhir-fakes-tests");
        Directory.CreateDirectory(outDir.Path);
        var resourcePath = Path.Combine(outDir.Path, "r4-patient-x.json");
        var manifestPath = Path.Combine(outDir.Path, "r4-patient-x.manifest.json");
        await File.WriteAllTextAsync(manifestPath, "other run");

        // Act
        await ResourceCommand.ReportManifestAsync(resourcePath, new MutationManifest("x", 1, []), replaceExisting: false, CancellationToken.None);

        // Assert
        (await File.ReadAllTextAsync(manifestPath)).ShouldBe("other run");
        Environment.ExitCode.ShouldBe(1);
    }

    [Fact]
    public async Task GivenSeededRunWithEdgeCasesThenWithout_WhenRunningResourceIntoOneFolder_ThenNoStaleManifestRemains()
    {
        // Arrange
        Environment.ExitCode = 0;
        using var outDir = new TempDirectory("fhir-fakes-tests");

        // Act
        int withEdgeCases = await ResourceCommand.Create(new R4CoreSchemaProvider(), "r4")
            .Parse(["Patient", "--seed", "7", "--edge-cases", "--out", outDir.Path]).InvokeAsync();
        int manifestsBefore = Directory.GetFiles(outDir.Path, "*.manifest.json").Length;
        int withoutEdgeCases = await ResourceCommand.Create(new R4CoreSchemaProvider(), "r4")
            .Parse(["Patient", "--seed", "7", "--out", outDir.Path]).InvokeAsync();

        // Assert
        withEdgeCases.ShouldBe(0);
        withoutEdgeCases.ShouldBe(0);
        Environment.ExitCode.ShouldBe(0);
        manifestsBefore.ShouldBe(1);
        Directory.GetFiles(outDir.Path, "*.manifest.json").ShouldBeEmpty();
        Directory.GetFiles(outDir.Path, "*.json").Length.ShouldBe(1);
    }

    [Fact]
    public async Task GivenOnlyAnEarlierManifest_WhenWritingUnseededOutput_ThenFailsAndKeepsTheManifest()
    {
        // Arrange
        using var outDir = new TempDirectory("fhir-fakes-tests");
        Directory.CreateDirectory(outDir.Path);
        var resourcePath = Path.Combine(outDir.Path, "r4-patient-x.json");
        var manifestPath = Path.Combine(outDir.Path, "r4-patient-x.manifest.json");
        await File.WriteAllTextAsync(manifestPath, "earlier");

        // Act and Assert
        await Should.ThrowAsync<IOException>(() => ResourceCommand.WriteOutputAsync(resourcePath, "{}", replaceExisting: false, CancellationToken.None));
        File.Exists(resourcePath).ShouldBeFalse();
        (await File.ReadAllTextAsync(manifestPath)).ShouldBe("earlier");
    }

    [Fact]
    public void GivenReferenceTimesDifferingBelowOneSecond_WhenLabellingRuns_ThenLabelsDiffer()
    {
        // Arrange
        GenerationCliOptions.TryParseClock("2030-06-15T08:30:00.1Z", out var first, out _).ShouldBeTrue();
        GenerationCliOptions.TryParseClock("2030-06-15T08:30:00.9Z", out var second, out _).ShouldBeTrue();

        // Act
        string firstLabel = GenerationCliOptions.RunLabel(new FakeGenerationOptions { Clock = first });
        string secondLabel = GenerationCliOptions.RunLabel(new FakeGenerationOptions { Clock = second });

        // Assert
        firstLabel.ShouldBe("seed0-at20300615T0830001000000Z");
        secondLabel.ShouldBe("seed0-at20300615T0830009000000Z");
    }

    [Fact]
    public async Task GivenSameSeed_WhenRunningPopulationTwice_ThenFilesAreByteIdentical()
    {
        // Act
        var first = await RunAsync(PopulationCommand.Create(new R4CoreSchemaProvider(), "r4"), "--count", "1", "--from", "Texas", "--seed", "5");
        var second = await RunAsync(PopulationCommand.Create(new R4CoreSchemaProvider(), "r4"), "--count", "1", "--from", "Texas", "--seed", "5");

        // Assert
        AssertSucceeded(first);
        AssertSucceeded(second);
        first.Files.ShouldBe(second.Files);
    }

    [Fact]
    public async Task GivenDifferentSeeds_WhenRunningPopulation_ThenOutputDiffers()
    {
        // Act
        var first = await RunAsync(PopulationCommand.Create(new R4CoreSchemaProvider(), "r4"), "--count", "1", "--from", "Texas", "--seed", "1");
        var second = await RunAsync(PopulationCommand.Create(new R4CoreSchemaProvider(), "r4"), "--count", "1", "--from", "Texas", "--seed", "2");

        // Assert
        AssertSucceeded(first);
        AssertSucceeded(second);
        first.Files.Values.Single().ShouldNotBe(second.Files.Values.Single());
    }

    [Fact]
    public async Task GivenReferenceTime_WhenRunningScenario_ThenTimestampsFollowIt()
    {
        // Act
        var result = await RunAsync(
            ScenarioCommand.Create(new R4CoreSchemaProvider(), "r4"),
            "DiabeticPatient",
            "--reference-time",
            "2031-03-04T05:06:07Z");

        // Assert
        result.ExitCode.ShouldBe(0);
        var bundle = ParseJson(result.Files.Values.Single());
        var lastUpdated = bundle["entry"]!.AsArray()
            .Select(entry => entry!["resource"]!["meta"]!["lastUpdated"]!.GetValue<string>())
            .Distinct()
            .ToList();
        lastUpdated.ShouldBe([new DateTime(2031, 3, 4, 5, 6, 7, DateTimeKind.Utc).ToString("o")]);
    }

    [Fact]
    public async Task GivenNoSeed_WhenRunningScenarioTwice_ThenFilesAreByteIdenticalToSeedZero()
    {
        // Act
        var unseeded = await RunAsync(ScenarioCommand.Create(new R4CoreSchemaProvider(), "r4"), "DiabeticPatient");
        var seedZero = await RunAsync(ScenarioCommand.Create(new R4CoreSchemaProvider(), "r4"), "DiabeticPatient", "--seed", "0");

        // Assert
        AssertSucceeded(unseeded);
        AssertSucceeded(seedZero);
        unseeded.Files.ShouldBe(seedZero.Files);
    }

    [Fact]
    public async Task GivenSameArguments_WhenRunningWorkflowTwice_ThenFilesAreByteIdentical()
    {
        // Act
        var first = await RunAsync(WorkflowCommand.Create(new R4CoreSchemaProvider(), "r4"), "DailyAppointmentSchedule");
        var second = await RunAsync(WorkflowCommand.Create(new R4CoreSchemaProvider(), "r4"), "DailyAppointmentSchedule");

        // Assert
        AssertSucceeded(first);
        AssertSucceeded(second);
        first.Files.Count.ShouldBe(2);
        first.Files.ShouldBe(second.Files);
    }

    [Fact]
    public async Task GivenMalformedReferenceTime_WhenRunningPopulation_ThenExitsWithUsageError()
    {
        // Act
        var result = await RunAsync(
            PopulationCommand.Create(new R4CoreSchemaProvider(), "r4"),
            "--count",
            "1",
            "--reference-time",
            "not-a-date");

        // Assert
        result.ExitCode.ShouldBe(2);
        result.Files.ShouldBeEmpty();
    }

    private static async Task<RunResult> RunAsync(System.CommandLine.Command command, params string[] args)
    {
        Environment.ExitCode = 0;
        using var outDir = new TempDirectory("fhir-fakes-tests");

        // Created up front so a run that fails before writing still lists an empty folder.
        Directory.CreateDirectory(outDir.Path);
        int returned = await command.Parse([.. args, "--out", outDir.Path]).InvokeAsync();
        var files = new SortedDictionary<string, string>(
            Directory.GetFiles(outDir.Path).ToDictionary(file => Path.GetFileName(file), file => Convert.ToHexString(File.ReadAllBytes(file))),
            StringComparer.Ordinal);
        return new RunResult(returned != 0 ? returned : Environment.ExitCode, files);
    }

    private static JsonNode ParseJson(string fileBytesHex) => JsonNode.Parse(Convert.FromHexString(fileBytesHex))!;

    private static void AssertSucceeded(RunResult result)
    {
        result.ExitCode.ShouldBe(0);
        result.Files.ShouldNotBeEmpty();
    }

    /// <summary>
    /// The outcome of one command run. <see cref="Files"/> maps each output file name to the hex of its raw bytes, so
    /// comparing two runs compares bytes, including any BOM or line-ending difference.
    /// </summary>
    private sealed record RunResult(int ExitCode, SortedDictionary<string, string> Files);
}
