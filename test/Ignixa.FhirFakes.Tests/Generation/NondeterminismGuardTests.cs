// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Tests.Shared;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Generation;

/// <summary>
/// Generation is reproducible only if nothing reads the wall clock or unseeded randomness. Wall-clock reads and unseeded
/// Bogus constructors are banned everywhere in the library; unseeded randomness (<c>Random.Shared</c>,
/// <c>new Random(</c>, <c>Guid.NewGuid</c>) is allowed only in <c>Generation/UnseededEntropy.cs</c>, which standalone
/// builders use so independent builds never collide. Comment lines are skipped, so documentation may name the APIs.
/// </summary>
public class NondeterminismGuardTests
{
    private const string LibraryDirectory = "src/Core/Ignixa.FhirFakes";

    private const string UnseededEntropyFile = LibraryDirectory + "/Generation/UnseededEntropy.cs";

    private static readonly BannedApi[] Banned =
    [
        BannedApi.Literal("Random.Shared", UnseededEntropyFile),
        BannedApi.Literal("new Random(", UnseededEntropyFile),
        BannedApi.Literal("Guid.NewGuid", UnseededEntropyFile),
        BannedApi.Matching("DateTime.Now", @"\bDateTime\.Now\b"),
        BannedApi.Matching("DateTime.UtcNow", @"\bDateTime\.UtcNow\b"),
        BannedApi.Matching("DateTime.Today", @"\bDateTime\.Today\b"),
        BannedApi.Matching("DateTimeOffset.Now", @"\bDateTimeOffset\.Now\b"),
        BannedApi.Matching("DateTimeOffset.UtcNow", @"\bDateTimeOffset\.UtcNow\b"),
        BannedApi.Matching("new Faker()", @"\bnew\s+(Bogus\.)?Faker\(\s*\)"),
        BannedApi.Matching("new Randomizer()", @"\bnew\s+(Bogus\.)?Randomizer\(\s*\)"),
        BannedApi.Matching("target-typed new Faker/Randomizer", @"\b(Faker|Randomizer)\s+\w+\s*=\s*new\s*\(\s*\)"),

        // Wall-clock time is an explicit caller opt-in; the library itself never selects it.
        BannedApi.Literal("TimeProvider.System"),
    ];

    [Fact]
    public void GivenLibrarySources_WhenScanned_ThenNoNondeterministicApisOutsideTheUnseededEntropyHelper()
    {
        // Act
        IReadOnlyList<string> offenders = SourceGuard.FindOffenders(Banned, LibraryDirectory);

        // Assert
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
}