// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// A lab panel: the results reported together from one specimen. Each lab draw runs exactly one
/// panel, chosen with probability proportional to <see cref="Weight"/>.
/// </summary>
public sealed record PanelSpec
{
    private readonly IReadOnlyList<string> _items = ModelCollections.EmptyList<string>();
    private readonly IReadOnlyList<IReadOnlyList<double>>? _correlation;

    /// <summary>Codes of <c>items.lab</c> entries, in report order; at least one, no repeats.</summary>
    public IReadOnlyList<string> Items { get => _items; init => _items = ModelCollections.List(value); }

    /// <summary>Relative share of lab draws that run this panel; finite and at least 0, default 1.</summary>
    public double Weight { get; init; } = 1;

    /// <summary>
    /// The correlation matrix of the items' normal scores, rows and columns in <see cref="Items"/> order: symmetric,
    /// unit diagonal, entries in [-1, 1], positive definite. Read by the <c>correlated</c> tier, where it correlates both
    /// the items' patient baselines and their within-patient parts at each draw, so an item may be in only one panel with
    /// a matrix. Null means uncorrelated items.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<double>>? Correlation
    {
        get => _correlation;
        init => _correlation = value is null ? null : ModelCollections.List<IReadOnlyList<double>>([.. value.Select(row => ModelCollections.ListOrNull(row)!)]);
    }
}
