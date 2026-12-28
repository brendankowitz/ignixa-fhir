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

    private static readonly IReadOnlyList<BannedApi> Banned =
        PlatformDependentApis.Banned(stopwatchExemptFile: $"{LibraryDirectory}/Operations/CalibrationRun.cs");

    [Fact]
    public void GivenLibSources_WhenScanned_ThenNoNondeterministicApis()
    {
        // Act
        IReadOnlyList<string> offenders = SourceGuard.FindOffenders(Banned, LibraryDirectory);

        // Assert
        offenders.ShouldBeEmpty("Nondeterministic APIs are banned in the cohort library:" + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }
}