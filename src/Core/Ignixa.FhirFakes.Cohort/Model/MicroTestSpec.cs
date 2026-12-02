// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// One microbiology culture test, keyed by its code (by default a LOINC code; see <see cref="System"/>): how it is labelled, how often a specimen is sent for it, and
/// the specimen type it is run on.
/// </summary>
public sealed record MicroTestSpec
{
    /// <summary>Display text of the code.</summary>
    public string Display { get; init; } = null!;

    /// <summary>Relative share of microbiology specimens sent for this test; finite and at least 0, default 1.</summary>
    public double Weight { get; init; } = 1;

    /// <summary>The specimen type, a code of the HL7 v2 specimen type table (<c>v2-0487</c>), for example <c>BLD</c>.</summary>
    public string SpecimenType { get; init; } = null!;

    /// <summary>Display text of <see cref="SpecimenType"/>.</summary>
    public string SpecimenDisplay { get; init; } = null!;

    /// <summary>
    /// Share of this test's cultures that grow an organism, in [0, 1]; <see langword="null"/> (the default) to use
    /// <c>chains.testToOrganism.share</c>. Read only when that chain is set: without it no culture grows anything.
    /// </summary>
    public double? Positivity { get; init; }

    /// <summary>
    /// The code system the code belongs to (an absolute URI, not the model's <c>canonicals.localCodeSystem</c>), or
    /// <see langword="null"/> (the default) for the catalog's standard system.
    /// </summary>
    public string? System { get; init; }
}
