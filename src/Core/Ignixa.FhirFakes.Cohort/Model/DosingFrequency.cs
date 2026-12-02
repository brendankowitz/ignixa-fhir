// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// The closed vocabulary of <see cref="DosingSpec.Frequency"/>: the FHIR R4 timing abbreviations
/// (<c>http://hl7.org/fhir/ValueSet/timing-abbreviation</c>, codes of
/// <c>http://terminology.hl7.org/CodeSystem/v3-GTSAbbreviation</c>) given a whole number of times a day, with that number,
/// which an order's maximum dose per day counts.
/// </summary>
internal static class DosingFrequency
{
    /// <summary>The code system of the frequency codes.</summary>
    public const string System = "http://terminology.hl7.org/CodeSystem/v3-GTSAbbreviation";

    private static readonly (string Code, int DosesPerDay)[] Frequencies =
    [
        ("QD", 1),
        ("AM", 1),
        ("PM", 1),
        ("BED", 1),
        ("BID", 2),
        ("TID", 3),
        ("QID", 4),
        ("Q8H", 3),
        ("Q6H", 4),
        ("Q4H", 6),
        ("Q3H", 8),
        ("Q2H", 12),
        ("Q1H", 24),
    ];

    /// <summary>Every frequency code, for error messages.</summary>
    public static IEnumerable<string> Codes => Frequencies.Select(frequency => frequency.Code);

    /// <summary>The doses a day of <paramref name="code"/>, or null when it is not a frequency code.</summary>
    public static int? DosesPerDay(string? code)
    {
        foreach ((string candidate, int doses) in Frequencies)
        {
            if (string.Equals(candidate, code, StringComparison.Ordinal))
            {
                return doses;
            }
        }

        return null;
    }
}
