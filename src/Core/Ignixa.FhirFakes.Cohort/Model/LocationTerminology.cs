// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// The closed vocabularies of <see cref="UnitSpec"/>: unit roles and the HL7 v3 service delivery location type each
/// is written as (<c>http://terminology.hl7.org/CodeSystem/v3-RoleCode</c>), and the
/// <c>http://terminology.hl7.org/CodeSystem/location-physical-type</c> codes a unit may have. Displays are the
/// code systems' own. The building (<c>bu</c>) is reserved for the facility-level Location.
/// </summary>
internal static class LocationTerminology
{
    public const string BuildingCode = "bu";

    public const string BuildingDisplay = "Building";

    private static readonly (string Role, string Code, string Display)[] RoleTypes =
    [
        ("ward", "HU", "Hospital unit"),
        ("icu", "ICU", "Intensive care unit"),
        ("ed", "ER", "Emergency room"),
    ];

    private static readonly (string Code, string Display)[] UnitPhysicalTypeCodings =
    [
        ("wi", "Wing"),
        ("wa", "Ward"),
        ("lvl", "Level"),
        ("ro", "Room"),
        ("bd", "Bed"),
        ("area", "Area"),
    ];

    public static IEnumerable<string> Roles => RoleTypes.Select(entry => entry.Role);

    public static IEnumerable<string> UnitPhysicalTypes => UnitPhysicalTypeCodings.Select(entry => entry.Code);

    /// <summary>The v3-RoleCode type of <paramref name="role"/>, or null when it is not a unit role.</summary>
    public static (string Code, string Display)? RoleType(string role)
    {
        foreach ((string candidate, string code, string display) in RoleTypes)
        {
            if (string.Equals(candidate, role, StringComparison.Ordinal))
            {
                return (code, display);
            }
        }

        return null;
    }

    /// <summary>The display of unit physical type <paramref name="code"/>, or null when units may not have it.</summary>
    public static string? UnitPhysicalTypeDisplay(string code)
    {
        foreach ((string candidate, string display) in UnitPhysicalTypeCodings)
        {
            if (string.Equals(candidate, code, StringComparison.Ordinal))
            {
                return display;
            }
        }

        return null;
    }
}
