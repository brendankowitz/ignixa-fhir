// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cli.Commands;
using Ignixa.Specification.Generated;
using Ignixa.Tests.Shared;
using Shouldly;

namespace Ignixa.FhirFakes.Cli.Tests;

[Collection(CliExitCodeGroup.Name)]
public class PopulationCommandTests
{
    [Fact]
    public async Task GivenZeroPatients_WhenGeneratingCombinedBundle_ThenExitsWithCode1()
    {
        // Arrange
        Environment.ExitCode = 0;
        using var tempDir = new TempDirectory("fhir-fakes-tests");
        var schemaProvider = new R4CoreSchemaProvider();
        var command = PopulationCommand.Create(schemaProvider, "r4");
        var args = new[] { "--out", tempDir.Path, "--count", "0", "--from", "TX" };

        // Act
        var parseResult = command.Parse(args);
        await parseResult.InvokeAsync();

        // Assert
        Environment.ExitCode.ShouldBe(1);
    }

    [Fact]
    public async Task GivenZeroPatients_WhenGeneratingWithResolvedReferences_ThenExitsWithCode1()
    {
        // Arrange
        Environment.ExitCode = 0;
        using var tempDir = new TempDirectory("fhir-fakes-tests");
        var schemaProvider = new R4CoreSchemaProvider();
        var command = PopulationCommand.Create(schemaProvider, "r4");
        var args = new[] { "--out", tempDir.Path, "--count", "0", "--from", "TX", "--resolved-references" };

        // Act
        var parseResult = command.Parse(args);
        await parseResult.InvokeAsync();

        // Assert
        Environment.ExitCode.ShouldBe(1);
    }

    [Fact]
    public async Task GivenZeroPatients_WhenGeneratingNdjson_ThenExitsWithCode1()
    {
        // Arrange
        Environment.ExitCode = 0;
        using var tempDir = new TempDirectory("fhir-fakes-tests");
        var schemaProvider = new R4CoreSchemaProvider();
        var command = PopulationCommand.Create(schemaProvider, "r4");
        var args = new[] { "--out", tempDir.Path, "--count", "0", "--from", "TX", "--ndjson" };

        // Act
        var parseResult = command.Parse(args);
        await parseResult.InvokeAsync();

        // Assert
        Environment.ExitCode.ShouldBe(1);
    }

    [Fact]
    public async Task GivenValidPatients_WhenGeneratingCombinedBundle_ThenExitsSuccessfully()
    {
        // Arrange
        Environment.ExitCode = 0;
        using var tempDir = new TempDirectory("fhir-fakes-tests");
        var schemaProvider = new R4CoreSchemaProvider();
        var command = PopulationCommand.Create(schemaProvider, "r4");
        var args = new[] { "--out", tempDir.Path, "--count", "1", "--from", "TX" };

        // Act
        var parseResult = command.Parse(args);
        await parseResult.InvokeAsync();

        // Assert
        Environment.ExitCode.ShouldBe(0);
        Directory.GetFiles(tempDir.Path).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task GivenValidPatients_WhenGeneratingWithResolvedReferences_ThenExitsSuccessfully()
    {
        // Arrange
        Environment.ExitCode = 0;
        using var tempDir = new TempDirectory("fhir-fakes-tests");
        var schemaProvider = new R4CoreSchemaProvider();
        var command = PopulationCommand.Create(schemaProvider, "r4");
        var args = new[] { "--out", tempDir.Path, "--count", "1", "--from", "TX", "--resolved-references" };

        // Act
        var parseResult = command.Parse(args);
        await parseResult.InvokeAsync();

        // Assert
        Environment.ExitCode.ShouldBe(0);
        Directory.GetFiles(tempDir.Path).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task GivenValidPatients_WhenGeneratingNdjson_ThenExitsSuccessfully()
    {
        // Arrange
        Environment.ExitCode = 0;
        using var tempDir = new TempDirectory("fhir-fakes-tests");
        var schemaProvider = new R4CoreSchemaProvider();
        var command = PopulationCommand.Create(schemaProvider, "r4");
        var args = new[] { "--out", tempDir.Path, "--count", "1", "--from", "TX", "--ndjson" };

        // Act
        var parseResult = command.Parse(args);
        await parseResult.InvokeAsync();

        // Assert
        Environment.ExitCode.ShouldBe(0);
        Directory.GetFiles(tempDir.Path).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task GivenNdjsonOutput_WhenGeneratingPopulation_ThenRecordsAreSeparatedByLineFeedOnly()
    {
        // Arrange
        Environment.ExitCode = 0;
        using var tempDir = new TempDirectory("fhir-fakes-tests");
        var command = PopulationCommand.Create(new R4CoreSchemaProvider(), "r4");

        // Act
        await command.Parse(["--out", tempDir.Path, "--count", "2", "--from", "TX", "--ndjson"]).InvokeAsync();

        // Assert
        Environment.ExitCode.ShouldBe(0);
        var files = Directory.GetFiles(tempDir.Path, "*.ndjson");
        files.ShouldNotBeEmpty();
        foreach (var file in files)
        {
            var bytes = await File.ReadAllBytesAsync(file);
            bytes.AsSpan().IndexOf("\r\n"u8).ShouldBe(-1, file);
            bytes[^1].ShouldBe((byte)'\n', file);
        }
    }
}
