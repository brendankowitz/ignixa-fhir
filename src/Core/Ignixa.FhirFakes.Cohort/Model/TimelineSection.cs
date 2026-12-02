// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// When things happen.
/// </summary>
public sealed record TimelineSection
{
    /// <summary>The engine-owned time zone rule local times are written in; only <c>us-eastern</c> exists.</summary>
    public string TimeZone { get; init; } = null!;

    /// <summary>Days from one discharge to the next admission (numeric, at least 0).</summary>
    public DistributionSpec InterAdmissionGapDays { get; init; } = null!;

    /// <summary>Hours from ED arrival to hospital admission for stays that arrive through the ED (numeric, at least 0).</summary>
    public DistributionSpec EdToAdmissionHours { get; init; } = null!;
}
