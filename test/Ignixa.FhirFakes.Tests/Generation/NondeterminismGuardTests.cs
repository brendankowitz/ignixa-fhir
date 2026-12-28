// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Tests.Shared;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Generation;

/// <summary>
/// Generation is reproducible only if nothing reads the wall clock, the host's time zone, unseeded randomness or a hash
/// code, which differs per process. These and unseeded Bogus constructors are banned everywhere in the library, except that
/// unseeded randomness (<c>Random.Shared</c>, <c>new Random(</c>, <c>Guid.NewGuid</c>) is allowed in
/// <c>Generation/UnseededEntropy.cs</c>, which standalone builders use so independent builds never collide, and hash codes
/// in one-line <c>GetHashCode</c> overrides. Comment lines are skipped, so documentation may name the APIs.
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
        BannedApi.Literal("Guid.CreateVersion7"),
        BannedApi.Literal("RandomNumberGenerator"),
        BannedApi.Literal("Environment.TickCount"),
        BannedApi.Literal("Stopwatch"),
        BannedApi.Matching("host time zone", @"\bTimeZoneInfo\.Local\b|\.ToLocalTime\b|\bGetLocalNow\b|\.LocalDateTime\b"),
        BannedApi.Matching("hash code outside a GetHashCode override", @"^(?!.*\boverride\s+int\s+GetHashCode\(\)).*\b(?:Get)?HashCode\b"),

        // A Faker, whatever its constructor arguments, is seeded only by an initializer that sets Random.
        BannedApi.Matching("new Faker without Random", @"\bnew\s+(?:Bogus\.)?Faker\b(?!(?:\s*\([^()]*\))?\s*\{[^}]*\bRandom\s*=)"),
        BannedApi.Matching("new Randomizer()", @"\bnew\s+(Bogus\.)?Randomizer\(\s*\)"),
        BannedApi.Matching("target-typed new Faker without Random", @"\bFaker\s+\w+\s*=\s*new\s*\([^()]*\)(?!\s*\{[^}]*\bRandom\s*=)"),
        BannedApi.Matching("target-typed new Randomizer", @"\bRandomizer\s+\w+\s*=\s*new\s*\(\s*\)"),
        BannedApi.Matching("target-typed new Random", @"\bRandom\s+\w+\s*=\s*new\s*\("),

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
    [InlineData("var options = new FakeGenerationOptions { Seed = id.GetHashCode(StringComparison.Ordinal) };")]
    [InlineData("var seed = HashCode.Combine(state, index);")]
    [InlineData("var faker = new Faker(\"de\");")]
    [InlineData("var faker = new Bogus.Faker(locale) { Locale = locale };")]
    [InlineData("private Faker _faker = new(\"de\");")]
    [InlineData("Randomizer randomizer = new();")]
    [InlineData("Random r = new();")]
    [InlineData("private readonly Random _random = new(42);")]
    [InlineData("var id = Guid.CreateVersion7();")]
    [InlineData("var value = RandomNumberGenerator.GetInt32(10);")]
    [InlineData("var seed = Environment.TickCount;")]
    [InlineData("var seed = Environment.TickCount64;")]
    [InlineData("var watch = Stopwatch.StartNew();")]
    [InlineData("var zone = TimeZoneInfo.Local;")]
    [InlineData("var local = context.CurrentTime.ToLocalTime();")]
    [InlineData("var now = Clock.GetLocalNow();")]
    [InlineData("var local = instant.LocalDateTime;")]
    public void GivenOffendingLine_WhenMatched_ThenAGuardPatternCatchesIt(string line)
    {
        // Act
        var matched = Banned.Any(api => api.Pattern.IsMatch(line));

        // Assert
        matched.ShouldBeTrue();
    }

    [Theory]
    [InlineData("var faker = new Faker { Random = new Randomizer(seed) };")]
    [InlineData("var faker = new Faker(locale) { Random = randomizer };")]
    [InlineData("Randomizer randomizer = new(seed);")]
    [InlineData("public override int GetHashCode() => HashCode.Combine(System, Code);")]
    [InlineData("public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;")]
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