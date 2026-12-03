// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Messiness;

/// <summary>
/// The reading <see cref="FaultKind.ImplausibleValue"/> writes for a measured item: <see cref="Factor"/> times the item's
/// reach, the larger magnitude of its value distribution's ends and at least 1, so for a monotone distribution it lies an
/// order of magnitude beyond every value the item can take. The engine writes it, model validation and the learner check
/// that the item's decimals can write it, and the learner's census separates it from the item's values.
/// </summary>
internal static class ImplausibleReading
{
    /// <summary>How far beyond the item's reach an implausible reading lies, as a multiple.</summary>
    public const double Factor = 10;

    /// <summary>The reading for an item whose value distribution ends at <paramref name="lowest"/> and <paramref name="highest"/>.</summary>
    public static double Of(double lowest, double highest) =>
        Factor * Math.Max(1, Math.Max(Math.Abs(lowest), Math.Abs(highest)));
}
