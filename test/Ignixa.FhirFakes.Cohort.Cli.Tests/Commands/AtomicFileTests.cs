// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

/// <summary>
/// <see cref="AtomicFile.WriteAllAsync"/> writes a set of files all or none: when a later file cannot be put in place, the
/// earlier ones are put back as they were.
/// </summary>
public sealed class AtomicFileTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task GivenPreviousFilesAndASecondMoveThatFails_WhenWritten_ThenTheFirstIsRestoredAndNothingIsLeftOver()
    {
        // Arrange: a previous pair, then a directory where the second file goes, so its move fails.
        Directory.CreateDirectory(_temp.Path);
        var first = new FileInfo(_temp.Sub("verify.json"));
        var second = new FileInfo(_temp.Sub("verify.md"));
        await File.WriteAllTextAsync(first.FullName, "old json");
        Directory.CreateDirectory(second.FullName);

        // Act
        CommandFailedException exception = await Should.ThrowAsync<CommandFailedException>(
            () => AtomicFile.WriteAllAsync([(first, "new json"u8.ToArray()), (second, "new md"u8.ToArray())], "report", CancellationToken.None));

        // Assert
        exception.ExitCode.ShouldBe(ExitCodes.Error);
        exception.Message.ShouldContain("verify.md");
        exception.Message.ShouldContain("restored");
        exception.Message.ShouldNotContain("Cleaning up also failed");
        (await File.ReadAllTextAsync(first.FullName)).ShouldBe("old json");
        Directory.GetFiles(_temp.Path).Select(Path.GetFileName).ShouldBe(["verify.json"]);
    }

    [Fact]
    public async Task GivenNoPreviousFilesAndASecondMoveThatFails_WhenWritten_ThenTheFirstIsRemoved()
    {
        // Arrange
        Directory.CreateDirectory(_temp.Path);
        var first = new FileInfo(_temp.Sub("verify.json"));
        var second = new FileInfo(_temp.Sub("verify.md"));
        Directory.CreateDirectory(second.FullName);

        // Act
        await Should.ThrowAsync<CommandFailedException>(
            () => AtomicFile.WriteAllAsync([(first, "new json"u8.ToArray()), (second, "new md"u8.ToArray())], "report", CancellationToken.None));

        // Assert
        Directory.GetFiles(_temp.Path).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenTheUsersOwnTmpAndBakFilesBesideTheTarget_WhenWritten_ThenTheyAreUntouched()
    {
        // Arrange
        Directory.CreateDirectory(_temp.Path);
        var plan = new FileInfo(_temp.Sub("plan.json"));
        await File.WriteAllTextAsync(plan.FullName, "old plan");
        await File.WriteAllTextAsync(plan.FullName + ".bak", "my backup");
        await File.WriteAllTextAsync(plan.FullName + ".tmp", "my temp");

        // Act: once alone and once as the first of a set, which is the one that is backed up.
        await AtomicFile.WriteAsync(plan, "new plan"u8.ToArray(), "plan", CancellationToken.None);
        await AtomicFile.WriteAllAsync([(plan, "newer plan"u8.ToArray()), (new FileInfo(_temp.Sub("other.json")), "other"u8.ToArray())], "plan", CancellationToken.None);

        // Assert
        (await File.ReadAllTextAsync(plan.FullName)).ShouldBe("newer plan");
        (await File.ReadAllTextAsync(plan.FullName + ".bak")).ShouldBe("my backup");
        (await File.ReadAllTextAsync(plan.FullName + ".tmp")).ShouldBe("my temp");
        Directory.GetFiles(_temp.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal).ShouldBe(["other.json", "plan.json", "plan.json.bak", "plan.json.tmp"]);
    }

    [Fact]
    public async Task GivenPreviousFiles_WhenWritten_ThenBothAreReplacedAndNoBackupIsLeft()
    {
        // Arrange
        Directory.CreateDirectory(_temp.Path);
        var first = new FileInfo(_temp.Sub("verify.json"));
        var second = new FileInfo(_temp.Sub("verify.md"));
        await File.WriteAllTextAsync(first.FullName, "old json");
        await File.WriteAllTextAsync(second.FullName, "old md");

        // Act
        await AtomicFile.WriteAllAsync([(first, "new json"u8.ToArray()), (second, "new md"u8.ToArray())], "report", CancellationToken.None);

        // Assert
        (await File.ReadAllTextAsync(first.FullName)).ShouldBe("new json");
        (await File.ReadAllTextAsync(second.FullName)).ShouldBe("new md");
        Directory.GetFiles(_temp.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal).ShouldBe(["verify.json", "verify.md"]);
    }
}
