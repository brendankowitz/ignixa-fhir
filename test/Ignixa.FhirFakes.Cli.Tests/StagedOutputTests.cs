// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cli.Commands;
using Ignixa.Tests.Shared;
using Ignixa.Validation;
using Shouldly;

namespace Ignixa.FhirFakes.Cli.Tests;

/// <summary>
/// Covers how output files are replaced and how a validator that could not run is classified.
/// </summary>
[Collection(CliExitCodeGroup.Name)]
public class StagedOutputTests
{
    [Fact]
    public async Task GivenExistingFile_WhenStagedWriteIsCancelledBeforeStarting_ThenFileIsUnchangedAndNoStagingFileRemains()
    {
        // Arrange
        using var dir = new TempDirectory("fhir-fakes-tests");
        Directory.CreateDirectory(dir.Path);
        var path = dir.Sub("r4-population.ndjson");
        await File.WriteAllTextAsync(path, "earlier");
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        // Act
        await Should.ThrowAsync<OperationCanceledException>(
            () => StagedFile.WriteAsync(path, (writer, ct) => writer.WriteAsync("new".AsMemory(), ct), cancellation.Token));

        // Assert
        (await File.ReadAllTextAsync(path)).ShouldBe("earlier");
        Directory.GetFiles(dir.Path).ShouldBe([path]);
    }

    [Fact]
    public async Task GivenExistingFile_WhenStagedWriteFailsMidway_ThenFileIsUnchangedAndNoStagingFileRemains()
    {
        // Arrange
        using var dir = new TempDirectory("fhir-fakes-tests");
        Directory.CreateDirectory(dir.Path);
        var path = dir.Sub("r4-population.ndjson");
        await File.WriteAllTextAsync(path, "earlier");

        // Act
        await Should.ThrowAsync<InvalidOperationException>(() => StagedFile.WriteAsync(
            path,
            async (writer, ct) =>
            {
                await writer.WriteAsync("partial".AsMemory(), ct);
                throw new InvalidOperationException("boom");
            },
            CancellationToken.None));

        // Assert
        (await File.ReadAllTextAsync(path)).ShouldBe("earlier");
        Directory.GetFiles(dir.Path).ShouldBe([path]);
    }

    [Fact]
    public async Task GivenExistingFile_WhenStagedWriteCompletes_ThenFileIsReplaced()
    {
        // Arrange
        using var dir = new TempDirectory("fhir-fakes-tests");
        Directory.CreateDirectory(dir.Path);
        var path = dir.Sub("r4-population.ndjson");
        await File.WriteAllTextAsync(path, "earlier");

        // Act
        await StagedFile.WriteAsync(path, (writer, ct) => writer.WriteAsync("new".AsMemory(), ct), CancellationToken.None);

        // Assert
        (await File.ReadAllTextAsync(path)).ShouldBe("new");
        Directory.GetFiles(dir.Path).ShouldBe([path]);
    }

    [Fact]
    public void GivenMissingAndExistingPaths_WhenCheckingExistence_ThenOnlyTheExistingPathExists()
    {
        // Arrange
        using var dir = new TempDirectory("fhir-fakes-tests");
        Directory.CreateDirectory(dir.Path);
        var existing = dir.Sub("present.json");
        File.WriteAllText(existing, "{}");

        // Act & Assert
        ResourceCommand.PathExists(existing).ShouldBeTrue();
        ResourceCommand.PathExists(dir.Sub("absent.json")).ShouldBeFalse();
        ResourceCommand.PathExists(Path.Combine(dir.Sub("missing-folder"), "absent.json")).ShouldBeFalse();
    }

    [Fact]
    public void GivenValidResultWithTerminologyServiceWarning_WhenClassified_ThenItIsAnInfrastructureFailure()
    {
        // Arrange
        var result = new ValidationResult(
            isValid: true,
            issues: [new ValidationIssue(IssueSeverity.Warning, ValidationHelper.TerminologyErrorCode, "Patient.maritalStatus", "terminology service unavailable")]);

        using var console = new ConsoleCapture();

        // Act
        bool failed = ValidationHelper.IsInfrastructureFailure(result);
        ValidationHelper.DisplayResults(result, "Patient", "r4");

        // Assert
        failed.ShouldBeTrue();
        console.Out.ShouldContain("VALIDATION INCOMPLETE");
        console.Out.ShouldNotContain("✓ VALID");
    }
}
