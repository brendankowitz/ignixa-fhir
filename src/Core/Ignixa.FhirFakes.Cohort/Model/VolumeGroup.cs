// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// The count model of one volume group: a count distribution per length-of-stay bin, scaled by a density dial.
/// </summary>
public sealed record VolumeGroup
{
    private readonly IReadOnlyDictionary<string, DistributionSpec> _counts = ModelCollections.EmptyMap<DistributionSpec>();

    /// <summary>Multiplies the expected count; at least 0, default 1.</summary>
    /// <remarks>
    /// The scaled count is rounded half away from zero per stay, so the dial is not linear everywhere: a group whose
    /// count is the constant 1 per visit (such as <c>edTriage</c> in the shipped model) emits nothing below 0.5 and one
    /// assessment from 0.5 up to 1.5; and the condition groups (<c>diagnosis</c>, <c>edDiagnosis</c>), whose codes are
    /// distinct within an encounter, saturate above 1 at the number of positively weighted <c>items.diagnosis</c> codes.
    /// </remarks>
    public double Density { get; init; } = 1;

    /// <summary>Count distributions (numeric, at least 0) keyed by length-of-stay bin; every bin has one.</summary>
    public IReadOnlyDictionary<string, DistributionSpec> Counts { get => _counts; init => _counts = ModelCollections.SortedMap(value); }
}
