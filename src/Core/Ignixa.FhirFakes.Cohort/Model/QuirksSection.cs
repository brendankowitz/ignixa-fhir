// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Systematic quirks: the flavor's own temporal shape, applied by the engine to every eligible resource. They are not
/// faults: no fault catalogue entry, ledger record or <c>messiness.scale</c> reaches them. A quirk applies when both
/// <see cref="Enabled"/> and its own switch are on.
/// </summary>
public sealed record QuirksSection
{
    /// <summary>Switches every quirk on or off as a group; default on.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// A hospital stay's last location period ends after the stay; ED and ICU locations end with their encounter. Default on.
    /// </summary>
    public bool LastLocationOverrun { get; init; } = true;

    /// <summary>An ED visit ends before the hospital stay it leads to starts; default on.</summary>
    public bool EdEndsBeforeAdmission { get; init; } = true;

    /// <summary>Hospital procedure times are padded to local midnight of their day; default on.</summary>
    public bool MidnightProcedureTimes { get; init; } = true;

    internal bool AppliesLastLocationOverrun => Enabled && LastLocationOverrun;

    internal bool AppliesEdEndsBeforeAdmission => Enabled && EdEndsBeforeAdmission;

    internal bool AppliesMidnightProcedureTimes => Enabled && MidnightProcedureTimes;
}
