// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cli.Commands;
using Ignixa.FhirFakes.EdgeCases;
using Ignixa.Specification.Generated;
using Ignixa.Tests.Shared;
using Shouldly;

namespace Ignixa.FhirFakes.Cli.Tests;

/// <summary>
/// Covers what the <c>resource</c> command leaves on disk when a run is rejected or fails.
/// </summary>
[Collection(CliExitCodeGroup.Name)]
public class ResourceCommandOutputTests
{
    [Theory]
    [InlineData("bogus")]
    [InlineData("unicode,bogus,also-bogus")]
    public async Task GivenSeededOutput_WhenRerunWithAnUnknownEdgeCaseSelector_ThenExitsTwoAndLeavesTheFilesUnchanged(string selectors)
    {
        // Arrange
        using var outDir = new TempDirectory("fhir-fakes-tests");
        (await RunResourceAsync("Patient", "--seed", "7", "--edge-cases", "temporal", "--out", outDir.Path)).ShouldBe(0);
        var before = Snapshot(outDir.Path);
        using var console = new ConsoleCapture();

        // Act
        int exitCode = await RunResourceAsync("Patient", "--seed", "7", "--edge-cases", selectors, "--out", outDir.Path);

        // Assert
        exitCode.ShouldBe(2);
        before.Count.ShouldBe(2);
        Snapshot(outDir.Path).ShouldBe(before);
        console.Error.ShouldContain("'bogus'");
        console.Error.ShouldNotContain("'unicode'");
        if (selectors.Contains("also-bogus", StringComparison.Ordinal))
        {
            console.Error.ShouldContain("'also-bogus'");
        }
    }

    [Theory]
    [InlineData("NotAType", "maximum")]
    [InlineData("condition", "maximum")]
    [InlineData("NotAType", "realistic")]
    public async Task GivenUnknownOrMiscasedResourceType_WhenGeneratingFromTheSchema_ThenExitsTwoWithoutOutput(string resourceType, string density)
    {
        // Arrange
        using var outDir = new TempDirectory("fhir-fakes-tests");
        using var console = new ConsoleCapture();

        // Act
        int exitCode = await RunResourceAsync(resourceType, "--density", density, "--seed", "1", "--out", outDir.Path);

        // Assert
        exitCode.ShouldBe(2);
        Directory.Exists(outDir.Path).ShouldBeFalse();
        console.Error.ShouldContain($"'{resourceType}' is not a FHIR R4 resource type");
    }

    [Fact]
    public async Task GivenMiscasedResourceType_WhenGeneratingFromTheSchema_ThenSuggestsTheFhirName()
    {
        // Arrange
        using var outDir = new TempDirectory("fhir-fakes-tests");
        using var console = new ConsoleCapture();

        // Act
        await RunResourceAsync("condition", "--density", "maximum", "--out", outDir.Path);

        // Assert
        console.Error.ShouldContain("Did you mean 'Condition'?");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnotherRunsManifest_WhenPublishingUnseededOutput_ThenThrowsWithoutWritingAndKeepsTheManifest(bool withManifest)
    {
        // Arrange
        using var outDir = new TempDirectory("fhir-fakes-tests");
        Directory.CreateDirectory(outDir.Path);
        var resourcePath = Path.Combine(outDir.Path, "r4-patient-x.json");
        await File.WriteAllTextAsync(Path.Combine(outDir.Path, "r4-patient-x.manifest.json"), "other run");
        var before = Snapshot(outDir.Path);

        // Act
        await Should.ThrowAsync<IOException>(
            () => ResourceCommand.PublishAsync(resourcePath, "{}", withManifest ? new MutationManifest("x", 1, []) : null, replaceExisting: false, CancellationToken.None));

        // Assert
        Snapshot(outDir.Path).ShouldBe(before);
    }

    [Fact]
    public async Task GivenExistingResource_WhenWritingUnseededOutput_ThenOriginalBytesArePreserved()
    {
        // Arrange
        using var outDir = new TempDirectory("fhir-fakes-tests");
        Directory.CreateDirectory(outDir.Path);
        var resourcePath = Path.Combine(outDir.Path, "r4-patient-x.json");
        await File.WriteAllTextAsync(resourcePath, "earlier run");
        var before = Snapshot(outDir.Path);

        // Act
        var exception = await Should.ThrowAsync<IOException>(
            () => ResourceCommand.PublishAsync(resourcePath, "{}", new MutationManifest("x", 1, []), replaceExisting: false, CancellationToken.None));

        // Assert
        exception.Message.ShouldContain("--seed");
        Snapshot(outDir.Path).ShouldBe(before);
    }

    [Fact]
    public async Task GivenSeededOutput_WhenPublishingWithACancelledToken_ThenNothingChangesAndNoStagingFileRemains()
    {
        // Arrange
        using var outDir = new TempDirectory("fhir-fakes-tests");
        Directory.CreateDirectory(outDir.Path);
        var resourcePath = Path.Combine(outDir.Path, "r4-patient-x.json");
        await File.WriteAllTextAsync(resourcePath, "earlier resource");
        await File.WriteAllTextAsync(Path.Combine(outDir.Path, "r4-patient-x.manifest.json"), "earlier manifest");
        var before = Snapshot(outDir.Path);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        // Act
        await Should.ThrowAsync<OperationCanceledException>(
            () => ResourceCommand.PublishAsync(resourcePath, "{}", new MutationManifest("x", 1, []), replaceExisting: true, cancellation.Token));

        // Assert
        Snapshot(outDir.Path).ShouldBe(before);
    }

    [Fact]
    public async Task GivenADirectoryAtTheManifestPath_WhenRerunningSeededWithEdgeCases_ThenExitsOneWithoutSuccessOrStagingFiles()
    {
        // Arrange
        using var outDir = new TempDirectory("fhir-fakes-tests");
        (await RunResourceAsync("Patient", "--seed", "7", "--edge-cases", "temporal", "--out", outDir.Path)).ShouldBe(0);
        string manifestPath = Directory.GetFiles(outDir.Path, "*.manifest.json").Single();
        string resourcePath = Directory.GetFiles(outDir.Path).Single(path => path != manifestPath);
        File.Delete(manifestPath);
        Directory.CreateDirectory(manifestPath);
        using var console = new ConsoleCapture();

        // Act
        int exitCode = await RunResourceAsync("Patient", "--seed", "7", "--edge-cases", "unicode", "--out", outDir.Path);

        // Assert
        exitCode.ShouldBe(1);
        Snapshot(outDir.Path).Keys.ShouldBe([Path.GetFileName(resourcePath), Path.GetFileName(manifestPath)], ignoreOrder: true);
        console.Out.ShouldNotContain("✓ Generated");
        console.Error.ShouldContain(resourcePath);
        console.Error.ShouldContain(manifestPath);
    }

    [Fact]
    public async Task GivenAnEarlierManifestThatCannotBeReplaced_WhenRerunningSeeded_ThenNoStaleManifestRemains()
    {
        // Arrange
        using var outDir = new TempDirectory("fhir-fakes-tests");
        (await RunResourceAsync("Patient", "--seed", "7", "--edge-cases", "temporal", "--out", outDir.Path)).ShouldBe(0);
        string manifestPath = Directory.GetFiles(outDir.Path, "*.manifest.json").Single();
        byte[] earlierManifest = await File.ReadAllBytesAsync(manifestPath);
        int exitCode;
        using (var console = new ConsoleCapture())
        {
            // On Windows an open handle that allows deletion blocks replacing the file but not deleting it, so publishing
            // the new manifest fails after the resource is replaced. Other platforms replace it; either way the earlier
            // manifest must not survive beside the new resource.
            using var handle = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            // Act
            exitCode = await RunResourceAsync("Patient", "--seed", "7", "--edge-cases", "unicode", "--out", outDir.Path);
        }

        // Assert
        if (OperatingSystem.IsWindows())
        {
            exitCode.ShouldBe(1);
        }

        if (exitCode == 0)
        {
            (await File.ReadAllBytesAsync(manifestPath)).ShouldNotBe(earlierManifest);
        }
        else
        {
            File.Exists(manifestPath).ShouldBeFalse();
        }

        Directory.GetFiles(outDir.Path).Length.ShouldBe(exitCode == 0 ? 2 : 1);
    }

    [Fact]
    public async Task GivenUnknownFromLocation_WhenGeneratingAPatient_ThenWritesItVerbatimAsTheAddressCity()
    {
        // Arrange
        using var outDir = new TempDirectory("fhir-fakes-tests");
        using var console = new ConsoleCapture();

        // Act
        int exitCode = await RunResourceAsync("Patient", "--from", "Atlantis", "--seed", "1", "--out", outDir.Path);

        // Assert
        exitCode.ShouldBe(0);
        var file = Directory.GetFiles(outDir.Path).ShouldHaveSingleItem();
        using var patient = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(file));
        patient.RootElement.GetProperty("address")[0].GetProperty("city").GetString().ShouldBe("Atlantis");
    }

    internal static async Task<int> RunResourceAsync(params string[] args)
    {
        Environment.ExitCode = 0;
        int returned = await ResourceCommand.Create(new R4CoreSchemaProvider(), "r4").Parse(args).InvokeAsync();

        // Program.Main reports the action's own exit code when the parser or invocation did not fail.
        return returned != 0 ? returned : Environment.ExitCode;
    }

    /// <summary>Maps each file name under <paramref name="path"/> to the hex of its bytes; directories are listed with no bytes.</summary>
    internal static SortedDictionary<string, string> Snapshot(string path) =>
        new(
            Directory.GetFileSystemEntries(path).ToDictionary(
                entry => Path.GetFileName(entry),
                entry => Directory.Exists(entry) ? "<dir>" : Convert.ToHexString(File.ReadAllBytes(entry))),
            StringComparer.Ordinal);
}
