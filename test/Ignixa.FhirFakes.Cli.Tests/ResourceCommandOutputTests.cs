// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cli.Commands;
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
