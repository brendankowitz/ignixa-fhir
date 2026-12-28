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

    private static readonly IReadOnlyList<BannedApi> Banned = PlatformDependentApis.Banned();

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
    [InlineData("double y = double.Exp(x);")]
    [InlineData("double y = double.Log(x);")]
    [InlineData("double y = double.Pow(x, 2);")]
    [InlineData("float y = float.SinCos(x).Sin;")]
    [InlineData("double[] y = [.. xs.Select(Math.Exp)];")]
    [InlineData("double y = Math.Tan(x);")]
    [InlineData("double y = Math.Atan2(x, 1);")]
    [InlineData("double y = Math.Tanh(x);")]
    [InlineData("double y = Math.Cbrt(x);")]
    [InlineData("double y = Math.Log2(x);")]
    [InlineData("var (s, c) = Math.SinCos(x);")]
    [InlineData("double y = double.FusedMultiplyAdd(x, x, 1);")]
    [InlineData("using M = System.Math;")]
    [InlineData("using M = global::System.MathF;")]
    [InlineData("var random = Random.Shared;")]
    [InlineData("byte[] bytes = RandomNumberGenerator.GetBytes(8);")]
    [InlineData("var id = Guid.NewGuid();")]
    [InlineData("var id = Guid.CreateVersion7();")]
    [InlineData("var now = DateTime.UtcNow;")]
    [InlineData("var now = DateTimeOffset.Now;")]
    [InlineData("var today = DateTime.Today;")]
    [InlineData("var clock = TimeProvider.System;")]
    [InlineData("long ticks = Environment.TickCount64;")]
    [InlineData("var local = instant.ToLocalTime();")]
    [InlineData("var now = clock.GetLocalNow();")]
    [InlineData("var local = instant.LocalDateTime;")]
    [InlineData("int h = HashCode.Combine(a, b);")]
    [InlineData("var hashes = keys.Select(key => key.GetHashCode(StringComparison.Ordinal));")]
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
    [InlineData("double y = Math.Sqrt(Math.Max(Math.Abs(x), Math.Round(z)));")]
    [InlineData("double y = double.Parse(text, CultureInfo.InvariantCulture);")]
    [InlineData("var now = clock.GetUtcNow().UtcDateTime;")]
    [InlineData("var random = new KeyedRandom();")]
    [InlineData("ulong h = StableHash.Hash64(bytes, seed);")]
    public void GivenPortableLine_WhenMatched_ThenNoGuardPatternFires(string line)
    {
        // Act
        var matched = Banned.Any(api => api.Pattern.IsMatch(line));

        // Assert
        matched.ShouldBeFalse();
    }
}