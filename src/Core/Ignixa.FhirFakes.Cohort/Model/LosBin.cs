// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// One length-of-stay bin. A stay falls in the bin with the smallest <see cref="UpperDays"/> it is
/// below; the single open-ended bin takes the rest.
/// </summary>
public sealed record LosBin
{
    /// <summary>Exclusive upper bound in days, positive; <see langword="null"/> (or absent) for the open-ended last bin.</summary>
    public double? UpperDays { get; init; }
}
