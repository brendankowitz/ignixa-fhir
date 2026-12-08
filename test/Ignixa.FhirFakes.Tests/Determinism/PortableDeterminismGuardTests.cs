// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Tests.Shared;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Determinism;

/// <summary>
/// The determinism primitives, terminology and data-quality code feed byte-identical output (the cohort's included), so
/// besides the clock and entropy rules NondeterminismGuardTests applies to the whole library they may not touch APIs
/// whose results vary by platform, process or runtime: transcendental math, per-process hash codes, host time zones,
/// any <c>Random</c> and timers. Comment lines are skipped, so documentation may name a banned API.
/// </summary>
public class PortableDeterminismGuardTests
{
    private static readonly string[] ScannedDirectories =
    [
        "src/Core/Ignixa.FhirFakes/Determinism",
        "src/Core/Ignixa.FhirFakes/Terminology",
        "src/Core/Ignixa.FhirFakes/DataQuality",
    ];

    private static readonly BannedApi[] Banned =
    [
        .. new[]
        {
            "Math.Exp(", "Math.Log(", "Math.Log10(", "Math.Pow(", "Math.Sin(", "Math.Cos(", "MathF.", "FusedMultiplyAdd",
            "new Random(", "Random.Shared", "Guid.NewGuid", "DateTime.UtcNow", "DateTime.Now", "DateTimeOffset.UtcNow",
            "DateTimeOffset.Now", "GetHashCode(", "TimeZoneInfo",
        }.Select(literal => BannedApi.Literal(literal)),
        BannedApi.Matching("HashCode", @"\bHashCode\b"),
        BannedApi.Matching("Random", @"\bRandom\b"),
        BannedApi.Matching("using static System.Math", @"\busing\s+static\s+System\.Math"),
        BannedApi.Matching("Stopwatch", "Stopwatch"),
    ];

    [Fact]
    public void GivenPortableSources_WhenScanned_ThenNoPlatformDependentApis()
    {
        // Act
        IReadOnlyList<string> offenders = SourceGuard.FindOffenders(Banned, ScannedDirectories);

        // Assert
        offenders.ShouldBeEmpty(
            "Use DeterministicMath, StableHash or KeyedRandom instead of platform-dependent APIs:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Theory]
    [InlineData("double y = Math.Exp(x);")]
    [InlineData("double y = System.Math.Log(x);")]
    [InlineData("float y = MathF.Sqrt(x);")]
    [InlineData("int h = key.GetHashCode();")]
    [InlineData("var hash = new HashCode();")]
    [InlineData("var zone = TimeZoneInfo.Local;")]
    [InlineData("private readonly Random _random;")]
    [InlineData("using static System.Math;")]
    [InlineData("long started = Stopwatch.GetTimestamp();")]
    public void GivenPlatformDependentLine_WhenMatched_ThenAGuardPatternCatchesIt(string line)
    {
        // Act
        var matched = Banned.Any(api => api.Pattern.IsMatch(line));

        // Assert
        matched.ShouldBeTrue();
    }

    [Theory]
    [InlineData("double y = DeterministicMath.Log(x);")]
    [InlineData("double y = Math.Floor(x);")]
    [InlineData("ulong h = StableHash.Hash64(bytes, seed);")]
    public void GivenPortableLine_WhenMatched_ThenNoGuardPatternFires(string line)
    {
        // Act
        var matched = Banned.Any(api => api.Pattern.IsMatch(line));

        // Assert
        matched.ShouldBeFalse();
    }
}