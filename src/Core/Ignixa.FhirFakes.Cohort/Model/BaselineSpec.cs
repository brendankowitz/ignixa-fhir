// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// The per-patient variance components of one measured item, keyed in <c>baselines</c> by its code and read only by the
/// <c>baseline</c> and <c>correlated</c> fidelity tiers. Both act on the item's normal score z, whose standard normal CDF
/// is the probability its value distribution is sampled at, so neither changes the item's marginal distribution.
/// </summary>
/// <remarks>
/// A value's score is <c>z = √s·b + √(1 − s)·e</c>: <c>b</c> is the patient's baseline for the item, drawn once per
/// patient, and <c>e</c> the within-patient part, drawn per measurement. Under <c>correlated</c>, <c>e</c> follows an AR(1)
/// chain over the item's successive measurements within a stay, in time order. An entry applies to the item in every catalog that has
/// its code, with a separate baseline per catalog.
/// </remarks>
public sealed record BaselineSpec
{
    /// <summary>
    /// The between-patient share <c>s</c> of the score's variance, in [0, 1); default 0. It is the correlation of two scores
    /// of one patient that share no AR(1) link.
    /// </summary>
    public double BetweenPatientShare { get; init; }

    /// <summary>
    /// The AR(1) coefficient φ between the within-patient parts of consecutive measurements within a stay, consecutive in
    /// time (effective instant, then draw index), in (-1, 1); default 0. Read by the <c>correlated</c> tier only.
    /// </summary>
    public double Lag1 { get; init; }
}
