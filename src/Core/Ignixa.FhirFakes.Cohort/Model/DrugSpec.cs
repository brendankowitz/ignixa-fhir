// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// One formulary drug, keyed by its code (by default an RxNorm concept id; see <see cref="System"/>); every facility's catalog lists it as a Medication.
/// </summary>
public sealed record DrugSpec
{
    /// <summary>Display text of the code.</summary>
    public string Display { get; init; } = null!;

    /// <summary>
    /// Relative share of medication orders, dispenses and administrations that choose this drug, alongside the
    /// compounds' weights; finite and at least 0, default 1. A drug used only as a compound ingredient has weight 0.
    /// </summary>
    public double Weight { get; init; } = 1;

    /// <summary>
    /// The code system the code belongs to (an absolute URI, not the model's <c>canonicals.localCodeSystem</c>), or
    /// <see langword="null"/> (the default) for the catalog's standard system.
    /// </summary>
    public string? System { get; init; }

    /// <summary>How the drug is given when picked, or <see langword="null"/> to write its orders, hospital dispenses and administrations without a dosage.</summary>
    public DosingSpec? Dosing { get; init; }
}
