// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// One lab item an <see cref="Episode"/> modulates: each result of <see cref="Item"/> drawn at or after the episode's anchor
/// within the stay is multiplied by <see cref="Factor"/> of its time since the anchor, then rounded to the item's decimals.
/// </summary>
/// <param name="Item">The <c>items.lab</c> code modulated.</param>
/// <param name="Trajectory">The shape of the factor over time.</param>
/// <param name="PeakRatio">The factor at the peak (a trough for <see cref="LabTrajectory.FallThenRecover"/>): at least 1 for
/// the rising shapes, in (0, 1] for the falling one.</param>
internal sealed record EpisodeLab(string Item, LabTrajectory Trajectory, double PeakRatio)
{
    /// <summary>Seconds from the anchor to the peak, for every trajectory: 6 hours.</summary>
    public const long PeakSeconds = 6 * 3600;

    /// <summary>Seconds from the anchor back to baseline, for the trajectories that return: 48 hours.</summary>
    public const long ReturnSeconds = 48 * 3600;

    /// <summary>
    /// The multiplicative factor <paramref name="secondsSinceAnchor"/> after the anchor, piecewise linear in time (basic IEEE
    /// arithmetic only, so identical on every machine): 1 before the anchor; from 1 at the anchor to <see cref="PeakRatio"/>
    /// at <see cref="PeakSeconds"/>; then <see cref="PeakRatio"/> for the rest of the stay (<c>rise-then-plateau</c>), or back
    /// to 1 at <see cref="ReturnSeconds"/> and 1 after it (<c>rise-then-fall</c>, <c>fall-then-recover</c>).
    /// </summary>
    public double Factor(long secondsSinceAnchor)
    {
        if (secondsSinceAnchor < 0)
        {
            return 1;
        }

        double excess = PeakRatio - 1;
        if (secondsSinceAnchor <= PeakSeconds)
        {
            return 1 + (excess * (secondsSinceAnchor / (double)PeakSeconds));
        }

        if (Trajectory == LabTrajectory.RiseThenPlateau)
        {
            return PeakRatio;
        }

        return secondsSinceAnchor >= ReturnSeconds
            ? 1
            : PeakRatio - (excess * ((secondsSinceAnchor - PeakSeconds) / (double)(ReturnSeconds - PeakSeconds)));
    }
}
