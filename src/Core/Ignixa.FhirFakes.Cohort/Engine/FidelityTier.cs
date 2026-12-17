// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// How a provider's measured values relate to each other; the model names them in <c>fidelity</c>.
/// </summary>
internal enum FidelityTier
{
    /// <summary>Each value is drawn from its item's marginal on its own.</summary>
    Independent,

    /// <summary>Values share a per-patient random effect per item, set by <c>baselines.*.betweenPatientShare</c>.</summary>
    Baseline,

    /// <summary>
    /// As <see cref="Baseline"/>, plus a Gaussian copula across a lab panel's items (<c>panels.*.correlation</c>) and an AR(1)
    /// chain over each item's successive values within a stay (<c>baselines.*.lag1</c>).
    /// </summary>
    Correlated,
}
