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
    public async Task GivenCancelledToken_WhenGeneratingPopulation_ThenExitsOneWithoutOutput()
    {
        // Arrange
        Environment.ExitCode = 0;
        using var tempDir = new TempDirectory("fhir-fakes-tests");
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        using var console = new ConsoleCapture();

        // Act
        int returned = await PopulationCommand.Create(new R4CoreSchemaProvider(), "r4")
            .Parse(["--out", tempDir.Path, "--count", "2", "--from", "TX"])
            .InvokeAsync(cancellationToken: cancellation.Token);

        // Assert
        (returned != 0 ? returned : Environment.ExitCode).ShouldBe(1);
        console.Error.ShouldContain("cancelled");
        Directory.Exists(tempDir.Path).ShouldBeFalse();
    }

    [Theory]
    [InlineData("--ndjson")]
    [InlineData("--resolved-references")]
    [InlineData("--seed")]
    public async Task GivenCancellationDuringGeneration_WhenGeneratingPopulation_ThenExitsOneWithoutWritingFiles(string mode)
    {
        // Arrange
        Environment.ExitCode = 0;
        using var tempDir = new TempDirectory("fhir-fakes-tests");
        using var cancellation = new CancellationTokenSource();
        string[] modeArgs = mode == "--seed" ? ["--seed", "3"] : [mode];
        var originalOut = Console.Out;
        using var output = new CancelOnLineWriter("Generating 3 patients", cancellation);
        Console.SetOut(output);
        int returned;
        try
        {
            // Act
            returned = await PopulationCommand.Create(new R4CoreSchemaProvider(), "r4")
                .Parse(["--out", tempDir.Path, "--count", "3", "--from", "TX", .. modeArgs])
                .InvokeAsync(cancellationToken: cancellation.Token);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        // Assert
        cancellation.IsCancellationRequested.ShouldBeTrue();
        (returned != 0 ? returned : Environment.ExitCode).ShouldBe(1);
        Directory.GetFiles(tempDir.Path).ShouldBeEmpty();
    }

    /// <summary>Cancels <paramref name="cancellation"/> as soon as a line starting with <paramref name="prefix"/> is written.</summary>
    private sealed class CancelOnLineWriter(string prefix, CancellationTokenSource cancellation) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            if (value?.StartsWith(prefix, StringComparison.Ordinal) == true)
            {
                cancellation.Cancel();
            }
        }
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
