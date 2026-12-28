// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Providers;

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// Items measured together at one instant, such as a lab panel or a chart round, with the correlation of their normal
/// scores that the <see cref="FidelityTier.Correlated"/> tier applies (none when <see cref="Correlation"/> is null) and the
/// blood pressures among them, which every tier keeps coherent (<see cref="BloodPressure"/>).
/// </summary>
internal sealed class ItemGroup
{
    private readonly MeasuredItem[] _items;

    /// <param name="items">The items, in report order.</param>
    /// <param name="correlation">The factor of their correlation matrix, sized to <paramref name="items"/>; or null.</param>
    public ItemGroup(MeasuredItem[] items, CorrelationFactor? correlation)
    {
        if (correlation is not null && correlation.Size != items.Length)
        {
            throw new ArgumentException($"The correlation has {correlation.Size} rows but the group {items.Length} items.", nameof(correlation));
        }

        _items = items;
        Correlation = correlation;
        BloodPressure = BloodPressureGroup.Of(items);
    }

    public ReadOnlySpan<MeasuredItem> Items => _items;

    public CorrelationFactor? Correlation { get; }

    /// <summary>The blood pressures measured together in the group, or null when it has fewer than two.</summary>
    public BloodPressureGroup? BloodPressure { get; }
}
