// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>The shape of an <see cref="EpisodeLab"/>'s multiplicative factor over time; see <see cref="EpisodeLab.Factor"/>.</summary>
internal enum LabTrajectory
{
    /// <summary><c>rise-then-plateau</c>: up to the peak ratio, then held there for the rest of the stay.</summary>
    RiseThenPlateau,

    /// <summary><c>rise-then-fall</c>: up to the peak ratio, then back down to baseline.</summary>
    RiseThenFall,

    /// <summary><c>fall-then-recover</c>: down to the (trough) ratio, then back up to baseline.</summary>
    FallThenRecover,
}
