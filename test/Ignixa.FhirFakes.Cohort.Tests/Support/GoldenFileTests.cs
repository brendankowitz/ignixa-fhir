// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

public sealed class GoldenFileTests : IDisposable
{
    private static readonly string CurrentHeader = $"# engineVersion={CohortInfo.EngineVersion}\n";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cohort-golden-tests-" + Path.GetRandomFileName());

    public GoldenFileTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void GivenMatchingContent_WhenAsserted_ThenPassesAndLeavesFileUntouched()
    {
        // Arrange
        string path = Golden(CurrentHeader + "a\nb\n");
        DateTime written = File.GetLastWriteTimeUtc(path);

        // Act
        GoldenFile.AssertMatches(path, Bytes("a\nb\n"), update: true);

        // Assert
        File.ReadAllText(path).ShouldBe(CurrentHeader + "a\nb\n");
        File.GetLastWriteTimeUtc(path).ShouldBe(written);
    }

    [Fact]
    public void GivenDifferentContent_WhenAsserted_ThenFailsWithOffset()
    {
        // Arrange
        string path = Golden(CurrentHeader + "abc\n");

        // Act
        var ex = Should.Throw<ShouldAssertException>(() => GoldenFile.AssertMatches(path, Bytes("abX\n"), update: false));

        // Assert
        ex.Message.ShouldContain("at content byte 2");
        ex.Message.ShouldContain("EngineVersion");
    }

    [Fact]
    public void GivenMissingGolden_WhenAssertedWithoutUpdate_ThenFailsWithCreateInstructions()
    {
        // Arrange
        string path = Path.Combine(_directory, "missing.ndjson");

        // Act
        var ex = Should.Throw<ShouldAssertException>(() => GoldenFile.AssertMatches(path, Bytes("a\n"), update: false));

        // Assert
        ex.Message.ShouldContain("COHORT_UPDATE_GOLDEN=1");
        File.Exists(path).ShouldBeFalse();
    }

    [Fact]
    public void GivenMissingGolden_WhenAssertedWithUpdate_ThenCreatesWithHeader()
    {
        // Arrange
        string path = Path.Combine(_directory, "nested", "created.ndjson");

        // Act
        GoldenFile.AssertMatches(path, Bytes("a\n"), update: true);

        // Assert
        File.ReadAllText(path).ShouldBe(CurrentHeader + "a\n");
    }

    [Fact]
    public void GivenDifferentContentAtCurrentVersion_WhenAssertedWithUpdate_ThenRefusesAndKeepsFile()
    {
        // Arrange
        string path = Golden(CurrentHeader + "old\n");

        // Act
        var ex = Should.Throw<ShouldAssertException>(() => GoldenFile.AssertMatches(path, Bytes("new\n"), update: true));

        // Assert
        ex.Message.ShouldContain("bump EngineVersion first");
        File.ReadAllText(path).ShouldBe(CurrentHeader + "old\n");
    }

    [Fact]
    public void GivenDifferentContentAtOlderVersion_WhenAssertedWithUpdate_ThenRewritesWithCurrentHeader()
    {
        // Arrange
        string path = Golden($"# engineVersion={CohortInfo.EngineVersion - 1}\nold\n");

        // Act
        GoldenFile.AssertMatches(path, Bytes("new\n"), update: true);

        // Assert
        File.ReadAllText(path).ShouldBe(CurrentHeader + "new\n");
    }

    [Fact]
    public void GivenGoldenWithoutHeader_WhenAsserted_ThenFailsNamingHeader()
    {
        // Arrange
        string path = Golden("a\n");

        // Act
        var ex = Should.Throw<ShouldAssertException>(() => GoldenFile.AssertMatches(path, Bytes("a\n"), update: false));

        // Assert
        ex.Message.ShouldContain("# engineVersion=N");
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private string Golden(string content)
    {
        string path = Path.Combine(_directory, Path.GetRandomFileName() + ".ndjson");
        File.WriteAllBytes(path, Bytes(content));
        return path;
    }
}
