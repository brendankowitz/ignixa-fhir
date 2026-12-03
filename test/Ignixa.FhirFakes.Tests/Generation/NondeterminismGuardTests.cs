// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.RegularExpressions;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Generation;

/// <summary>
/// Generation is reproducible only if nothing reads the wall clock or unseeded randomness. The library may use those
/// APIs in exactly one place: <c>Generation/UnseededEntropy.cs</c>, which standalone builders use so independent
/// builds never collide. Comment lines are ignored, so documentation may still mention the APIs.
/// </summary>
public class NondeterminismGuardTests
{
    private const string UnseededEntropyFile = "Generation/UnseededEntropy.cs";

    private static readonly string LibraryDirectory = Path.Combine("src", "Core", "Ignixa.FhirFakes");

    private static readonly BannedApi[] Banned =
    [
        new("Random.Shared", Literal("Random.Shared"), UnseededEntropyFile),
        new("new Random(", Literal("new Random("), UnseededEntropyFile),
        new("Guid.NewGuid", Literal("Guid.NewGuid"), UnseededEntropyFile),
        new("DateTime.Now", Word(@"DateTime\.Now"), null),
        new("DateTime.UtcNow", Word(@"DateTime\.UtcNow"), null),
        new("DateTime.Today", Word(@"DateTime\.Today"), null),
        new("DateTimeOffset.Now", Word(@"DateTimeOffset\.Now"), null),
        new("DateTimeOffset.UtcNow", Word(@"DateTimeOffset\.UtcNow"), null),
        new("new Faker()", new Regex(@"\bnew\s+(Bogus\.)?Faker\(\s*\)", RegexOptions.CultureInvariant), null),
        new("new Randomizer()", new Regex(@"\bnew\s+(Bogus\.)?Randomizer\(\s*\)", RegexOptions.CultureInvariant), null),
        new("target-typed new Faker/Randomizer", new Regex(@"\b(Faker|Randomizer)\s+\w+\s*=\s*new\s*\(\s*\)", RegexOptions.CultureInvariant), null),

        // Wall-clock time is an explicit caller opt-in; the library itself never selects it.
        new("TimeProvider.System", Literal("TimeProvider.System"), null),
    ];

    [Fact]
    public void GivenLibrarySources_WhenScanned_ThenNoNondeterministicApisOutsideTheUnseededEntropyHelper()
    {
        // Arrange
        var root = Path.Combine(FindRepoRoot(), LibraryDirectory);
        var files = Directory
            .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Where(relative => !relative.StartsWith("bin/", StringComparison.Ordinal) && !relative.StartsWith("obj/", StringComparison.Ordinal))
            .ToList();

        // Act
        var offenders = new List<string>();
        foreach (var relative in files)
        {
            var lines = File.ReadAllLines(Path.Combine(root, relative));
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                offenders.AddRange(Banned
                    .Where(api => api.Pattern.IsMatch(lines[i]) && !string.Equals(relative, api.ExemptFile, StringComparison.Ordinal))
                    .Select(api => $"{relative}:{i + 1}: {api.Name}"));
            }
        }

        // Assert
        files.ShouldContain(UnseededEntropyFile, "the exemption must point at an existing file");
        offenders.ShouldBeEmpty(
            "Use ScenarioContext/GenerationEntropy for seeded draws and ids, a TimeProvider for time, or UnseededEntropy for standalone builders:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Theory]
    [InlineData("var id = Guid.NewGuid();")]
    [InlineData("var now = DateTime.UtcNow;")]
    [InlineData("var now = DateTime.Now.AddDays(1);")]
    [InlineData("var today = DateTime.Today;")]
    [InlineData("var now = DateTimeOffset.UtcNow;")]
    [InlineData("var roll = Random.Shared.NextDouble();")]
    [InlineData("var random = new Random(42);")]
    [InlineData("var faker = new Faker();")]
    [InlineData("var randomizer = new Bogus.Randomizer();")]
    [InlineData("private readonly Faker _faker = new();")]
    [InlineData("var clock = TimeProvider.System;")]
    public void GivenOffendingLine_WhenMatched_ThenAGuardPatternCatchesIt(string line)
    {
        // Act
        var matched = Banned.Any(api => api.Pattern.IsMatch(line));

        // Assert
        matched.ShouldBeTrue();
    }

    [Theory]
    [InlineData("var faker = new Faker { Random = new Randomizer(seed) };")]
    [InlineData("var now = context.Now;")]
    [InlineData("var stamp = clock.GetUtcNow().UtcDateTime;")]
    public void GivenSeededOrClockedLine_WhenMatched_ThenNoGuardPatternFires(string line)
    {
        // Act
        var matched = Banned.Any(api => api.Pattern.IsMatch(line));

        // Assert
        matched.ShouldBeFalse();
    }

    private static Regex Literal(string literal) => new(Regex.Escape(literal), RegexOptions.CultureInvariant);

    private static Regex Word(string pattern) => new(@"\b" + pattern + @"\b", RegexOptions.CultureInvariant);

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "All.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException($"No All.sln in any ancestor of {AppContext.BaseDirectory}.");
    }

    private sealed record BannedApi(string Name, Regex Pattern, string? ExemptFile);
}
