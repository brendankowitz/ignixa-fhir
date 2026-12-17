// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics;
using Ignixa.FhirFakes.Cli.Commands;
using Ignixa.Specification.Generated;
using Ignixa.Tests.Shared;
using Shouldly;

namespace Ignixa.FhirFakes.Cli.Tests;

/// <summary>
/// Covers rerunning <c>scenario</c> and <c>workflow</c> into a folder that already holds their output. Their file names
/// come from the bundle contents, so a rerun targets the same path and must replace it rather than rewrite it in place.
/// </summary>
[Collection(CliExitCodeGroup.Name)]
public class RerunOutputTests
{
    [Theory]
    [InlineData("scenario", "DiabeticPatient", false)]
    [InlineData("workflow", "DailyAppointmentSchedule", false)]
    [InlineData("workflow", "DailyAppointmentSchedule", true)]
    public async Task GivenEarlierOutputFile_WhenRerunningTheSameCommand_ThenTheFileIsReplacedNotRewrittenInPlace(
        string commandName,
        string target,
        bool manifest)
    {
        // Arrange
        Environment.ExitCode = 0;
        using var outDir = new TempDirectory("fhir-fakes-tests");
        using var linkDir = new TempDirectory("fhir-fakes-tests");
        Directory.CreateDirectory(outDir.Path);
        Directory.CreateDirectory(linkDir.Path);
        using var console = new ConsoleCapture();
        await CreateCommand(commandName).Parse([target, "--out", outDir.Path]).InvokeAsync();
        var path = Directory.GetFiles(outDir.Path)
            .Single(file => file.EndsWith("-manifest.json", StringComparison.Ordinal) == manifest);
        var firstRunBytes = await File.ReadAllBytesAsync(path);
        await File.WriteAllTextAsync(path, "earlier");
        var hardLink = linkDir.Sub("earlier.json");
        CreateHardLink(hardLink, path);

        // Act
        int returned = await CreateCommand(commandName).Parse([target, "--out", outDir.Path]).InvokeAsync();

        // Assert
        (returned != 0 ? returned : Environment.ExitCode).ShouldBe(0);
        (await File.ReadAllBytesAsync(path)).ShouldBe(firstRunBytes);
        (await File.ReadAllTextAsync(hardLink)).ShouldBe("earlier");
        Directory.GetFiles(outDir.Path, ".*.tmp").ShouldBeEmpty();
    }

    private static System.CommandLine.Command CreateCommand(string name) => name switch
    {
        "scenario" => ScenarioCommand.Create(new R4CoreSchemaProvider(), "r4"),
        "workflow" => WorkflowCommand.Create(new R4CoreSchemaProvider(), "r4"),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown command."),
    };

    // A second name for the old inode shows whether the path was overwritten in place; a staged write leaves it alone.
    // Shells out to avoid unsafe P/Invoke marshalling.
    private static void CreateHardLink(string linkPath, string existingPath)
    {
        var startInfo = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe") { Arguments = $"/c mklink /H \"{linkPath}\" \"{existingPath}\"" }
            : new ProcessStartInfo("ln") { ArgumentList = { existingPath, linkPath } };
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        process.ExitCode.ShouldBe(0, output);
    }
}
