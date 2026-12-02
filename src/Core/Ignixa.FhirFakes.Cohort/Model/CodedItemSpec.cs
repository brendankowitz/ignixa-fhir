// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// One code of a coded catalog (diagnoses, procedures): how it is labelled and how often it is picked.
/// </summary>
public sealed record CodedItemSpec
{
    /// <summary>Display text of the code.</summary>
    public string Display { get; init; } = null!;

    /// <summary>Relative share of picks that choose this code; finite and at least 0, default 1.</summary>
    public double Weight { get; init; } = 1;

    /// <summary>
    /// The code system the code belongs to (an absolute URI, not the model's <c>canonicals.localCodeSystem</c>), or
    /// <see langword="null"/> (the default) for the catalog's standard system.
    /// </summary>
    public string? System { get; init; }

    /// <summary>
    /// A procedure code's SNOMED CT procedure category (FHIR R4 <c>Procedure.category</c>), such as <c>387713003</c> Surgical
    /// procedure; set with <see cref="CategoryDisplay"/>, on the procedure catalogs only. Null (the default) for none.
    /// </summary>
    public string? Category { get; init; }

    /// <summary>Display text of <see cref="Category"/>.</summary>
    public string? CategoryDisplay { get; init; }

    /// <summary>
    /// A procedure code's SNOMED CT body structure (FHIR R4 <c>Procedure.bodySite</c>), such as <c>44567001</c> Tracheal
    /// structure; set with <see cref="BodySiteDisplay"/>, on the procedure catalogs only. Null (the default) for none.
    /// </summary>
    public string? BodySite { get; init; }

    /// <summary>Display text of <see cref="BodySite"/>.</summary>
    public string? BodySiteDisplay { get; init; }
}
