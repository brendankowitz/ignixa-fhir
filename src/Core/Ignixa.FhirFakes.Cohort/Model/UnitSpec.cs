// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// One care unit every facility has, emitted as a Location within the facility's building.
/// </summary>
public sealed record UnitSpec
{
    /// <summary>Display name of the unit, the same in every facility.</summary>
    public string Name { get; init; } = null!;

    /// <summary>Clinical role: <c>ward</c>, <c>icu</c> or <c>ed</c>; written as the Location's service delivery type.</summary>
    public string Role { get; init; } = null!;

    /// <summary>
    /// A <c>location-physical-type</c> code for a place within a building (for example <c>wa</c> ward, <c>wi</c> wing,
    /// <c>ro</c> room); the building itself is <c>bu</c> and is emitted for every facility.
    /// </summary>
    public string PhysicalType { get; init; } = null!;
}
