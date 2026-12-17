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
/// Covers every generating command when <c>--out</c> names something that cannot be an output folder.
/// </summary>
[Collection(CliExitCodeGroup.Name)]
public class CommandOutputFolderTests
{
    [Theory]
    [InlineData("resource", "Patient", "--seed", "1")]
    [InlineData("scenario", "DiabeticPatient")]
    [InlineData("workflow", "DailyAppointmentSchedule")]
    [InlineData("population", "--count", "1", "--from", "Texas")]
    public async Task GivenOutputPathIsAFile_WhenGenerating_ThenExitsOneWithoutChangingIt(string commandName, params string[] args)
    {
        // Arrange
        Environment.ExitCode = 0;
        using var tempDir = new TempDirectory("fhir-fakes-tests");
        Directory.CreateDirectory(tempDir.Path);
        var outPath = tempDir.Sub("not-a-folder.txt");
        await File.WriteAllTextAsync(outPath, "keep me");
        using var console = new ConsoleCapture();

        // Act
        int returned = await CreateCommand(commandName).Parse([.. args, "--out", outPath]).InvokeAsync();

        // Assert
        (returned != 0 ? returned : Environment.ExitCode).ShouldBe(1);
        (await File.ReadAllTextAsync(outPath)).ShouldBe("keep me");
        Directory.GetFileSystemEntries(tempDir.Path).ShouldBe([outPath]);
    }

    private static System.CommandLine.Command CreateCommand(string name) => name switch
    {
        "resource" => ResourceCommand.Create(new R4CoreSchemaProvider(), "r4"),
        "scenario" => ScenarioCommand.Create(new R4CoreSchemaProvider(), "r4"),
        "workflow" => WorkflowCommand.Create(new R4CoreSchemaProvider(), "r4"),
        "population" => PopulationCommand.Create(new R4CoreSchemaProvider(), "r4"),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown command."),
    };
}
