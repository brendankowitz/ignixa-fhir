// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Tests.Shared;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests;

/// <summary>
/// Output must be identical on any machine, so the library may not touch APIs whose results vary by platform, clock,
/// process or runtime (transcendental math, randomness, wall clocks, per-process hash codes, host time zones). The
/// Ignixa.FhirFakes folders it builds on are held to the same rules by that project's PortableDeterminismGuardTests.
/// Comment lines are skipped, so documentation may name a banned API.
/// </summary>
public class BannedApiGuardTests
{
    private const string LibraryDirectory = "src/Core/Ignixa.FhirFakes.Cohort";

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
        BannedApi.Matching("Stopwatch", "Stopwatch", $"{LibraryDirectory}/Operations/CalibrationRun.cs"),
    ];

    [Fact]
    public void GivenLibSources_WhenScanned_ThenNoNondeterministicApis()
    {
        // Act
        IReadOnlyList<string> offenders = SourceGuard.FindOffenders(Banned, LibraryDirectory);

        // Assert
        offenders.ShouldBeEmpty("Nondeterministic APIs are banned in the cohort library:" + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }
}