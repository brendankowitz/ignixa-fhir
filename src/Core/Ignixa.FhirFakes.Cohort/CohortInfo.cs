// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort;

/// <summary>
/// Identity of the cohort engine. Generated output is a pure function of the engine version, the
/// effective model, the flavor, the seed and the output-affecting options.
/// </summary>
public static class CohortInfo
{
    /// <summary>
    /// Gets the single cohort flavor this engine generates. A property rather than a constant, like
    /// <see cref="EngineVersion"/>, so that consumers read the flavor of the engine they run against.
    /// </summary>
    public static string FlavorName { get; } = "acute-care";

    /// <summary>
    /// Gets the engine version, bumped whenever any existing output changes by even one byte; each value has a row in
    /// <c>ENGINE-VERSIONS.md</c>. A property rather than a constant so that consumers read the version of the engine they
    /// run against instead of the one they were compiled against.
    /// </summary>
    public static int EngineVersion { get; } = 5;
}
