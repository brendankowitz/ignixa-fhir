// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// A weighted choice among string keys: a pure function of a uniform draw.
/// </summary>
internal interface ICategoricalDistribution
{
    /// <summary>
    /// The keys in ordinal order, which is also the order their weights are laid out over [0, 1).
    /// </summary>
    IReadOnlyList<string> Keys { get; }

    /// <summary>
    /// Maps a uniform draw in [0, 1) to a key with positive weight; 1 is tolerated.
    /// </summary>
    string Pick(double u);
}
