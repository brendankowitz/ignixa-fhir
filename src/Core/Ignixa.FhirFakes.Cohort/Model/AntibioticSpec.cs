// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
using System.Text.Json.Serialization;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// One antibiotic of the susceptibility panel, keyed by its code (by default a LOINC susceptibility code; see <see cref="System"/>): how it is labelled, how often an
/// organism is tested against it, and how the results split between resistant, intermediate and susceptible.
/// </summary>
public sealed record AntibioticSpec
{
    /// <summary>Display text of the code.</summary>
    public string Display { get; init; } = null!;

    /// <summary>Relative share of susceptibility tests run against this antibiotic; finite and at least 0, default 1.</summary>
    public double Weight { get; init; } = 1;

    /// <summary>Share of results that are resistant (<c>R</c>), in [0, 1].</summary>
    [JsonRequired]
    public double Resistant { get; init; }

    /// <summary>
    /// Share of results that are intermediate (<c>I</c>), in [0, 1], default 0; with <see cref="Resistant"/> at most 1.
    /// The rest are susceptible (<c>S</c>).
    /// </summary>
    public double Intermediate { get; init; }

    /// <summary>
    /// The code system the code belongs to (an absolute URI, not the model's <c>canonicals.localCodeSystem</c>), or
    /// <see langword="null"/> (the default) for the catalog's standard system.
    /// </summary>
    public string? System { get; init; }
}
