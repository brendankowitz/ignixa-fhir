// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Fidelity tier per provider: <c>independent</c> samples each value from its marginal on its own; <c>baseline</c> adds
/// each patient's random effect from <c>baselines</c>; <c>correlated</c> also correlates a lab panel's items through
/// <c>panels.*.correlation</c> and chains successive values within a stay, in time order, by <c>baselines.*.lag1</c>. Every
/// tier keeps each item's marginal distribution. Charting has no cross-item correlation: <c>panels</c> are lab panels.
/// </summary>
/// <remarks>
/// Lowering a volume's density drops trailing events and, under <c>independent</c> and <c>baseline</c>, keeps every
/// remaining value. Under <c>correlated</c> a value also depends on the values before it in time, so the remaining values
/// change (their times, ids and other fields do not); output is still a pure function of the model and seed.
/// </remarks>
public sealed record FidelitySection
{
    internal const string Independent = "independent";

    internal const string Baseline = "baseline";

    internal const string Correlated = "correlated";

    /// <summary>The tier names, in increasing fidelity.</summary>
    internal static readonly string[] Tiers = [Independent, Baseline, Correlated];

    /// <summary>Tier of the labs provider; default <c>independent</c>.</summary>
    public string Labs { get; init; } = Independent;

    /// <summary>Tier of the charting provider; default <c>independent</c>.</summary>
    public string Charting { get; init; } = Independent;
}
