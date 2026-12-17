// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// A numeric distribution sampled by inverse transform: a pure function of a uniform draw.
/// </summary>
internal interface IDistribution
{
    /// <summary>
    /// Maps a uniform draw in [0, 1) to a value; 1 is tolerated and maps to the upper end.
    /// </summary>
    double Sample(double u);
}
