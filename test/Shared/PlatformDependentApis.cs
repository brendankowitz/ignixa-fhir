// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.Tests.Shared;

/// <summary>
/// The APIs banned from code whose output must be identical on any machine: transcendental math, randomness, wall clocks,
/// per-process hash codes, host time zones and timers.
/// </summary>
internal static class PlatformDependentApis
{
    // The Math members whose results IEEE 754 or integer arithmetic fixes exactly; every other member is banned.
    private const string ExactMathMembers = "Abs|BitDecrement|BitIncrement|Ceiling|Clamp|DivRem|Floor|Max|Min|PI|Round|Sign|Sqrt|Truncate";

    /// <summary>The banned APIs; <paramref name="stopwatchExemptFile"/> is the one repo-relative file that may time itself.</summary>
    public static IReadOnlyList<BannedApi> Banned(string? stopwatchExemptFile = null) =>
    [
        BannedApi.Matching("Math member that is not exact", $@"(?<!\w)Math\.(?!(?:{ExactMathMembers})\b)\w"),
        BannedApi.Matching("MathF", @"\bMathF\b"),
        BannedApi.Matching("using static or alias of System.Math", @"\busing\s+(?:static\s+|\w+\s*=\s*)(?:global::)?System\.Math"),
        BannedApi.Matching(
            "transcendental floating-point member",
            @"\b(?:double|float|Double|Single|Half)\.(?:Exp|Log|Pow|Sin|Cos|Tan|Asin|Acos|Atan|Cbrt|Hypot|RootN)\w*"),
        BannedApi.Literal("FusedMultiplyAdd"),
        BannedApi.Matching("Random", @"\bRandom\b"),
        BannedApi.Literal("RandomNumberGenerator"),
        BannedApi.Matching("random or time-based Guid", @"\bGuid\.(?:NewGuid|CreateVersion7)\b"),
        BannedApi.Matching("wall clock", @"\b(?:DateTime|DateTimeOffset)\.(?:Now|UtcNow|Today)\b|\bTimeProvider\.System\b|\bEnvironment\.TickCount"),
        BannedApi.Matching("Stopwatch", "Stopwatch", stopwatchExemptFile),
        BannedApi.Matching("host time zone", @"\bTimeZoneInfo\b|\.ToLocalTime\b|\bGetLocalNow\b|\.LocalDateTime\b"),
        BannedApi.Matching("per-process hash code", @"\b(?:Get)?HashCode\b"),
    ];
}
