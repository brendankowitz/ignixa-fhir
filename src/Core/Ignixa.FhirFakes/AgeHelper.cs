// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Generation;

namespace Ignixa.FhirFakes;

/// <summary>
/// Calendar-correct age and birth year calculations. Overloads without a reference date use
/// <see cref="FakeClock.ReferenceTime"/>; none read the wall clock.
/// </summary>
internal static class AgeHelper
{
    private const int MidYearMonth = 7;
    private const int MidYearDay = 1;

    private static DateTime ReferenceDate => FakeClock.ReferenceTime.UtcDateTime;

    /// <summary>
    /// Calculates the birth year for a given target age as of <see cref="FakeClock.ReferenceTime"/>, assuming a
    /// mid-year birthday (July 1).
    /// </summary>
    internal static int BirthYearFromAge(int age) => BirthYearFromAge(age, ReferenceDate);

    /// <summary>
    /// Calculates the birth year for a given target age as of <paramref name="asOf"/>, assuming a mid-year birthday
    /// (July 1). Uses calendar-correct <see cref="DateTime.AddYears"/> arithmetic to avoid off-by-one errors.
    /// </summary>
    internal static int BirthYearFromAge(int age, DateTime asOf)
    {
        var tentativeBirthYear = asOf.Year - age;
        return AgeFromBirthYear(tentativeBirthYear, asOf) == age ? tentativeBirthYear : tentativeBirthYear - 1;
    }

    /// <summary>
    /// Derives the birth year so that a person born on <paramref name="month"/>/<paramref name="day"/> is exactly
    /// <paramref name="age"/> years old as of <see cref="FakeClock.ReferenceTime"/>.
    /// </summary>
    internal static int BirthYearFromAge(int age, int month, int day) => BirthYearFromAge(age, month, day, ReferenceDate);

    /// <summary>
    /// Derives the birth year so that a person born on <paramref name="month"/>/<paramref name="day"/> is exactly
    /// <paramref name="age"/> years old as of <paramref name="asOf"/>. Unlike <see cref="BirthYearFromAge(int, DateTime)"/>,
    /// this uses the actual month/day rather than a July-1 assumption.
    /// </summary>
    internal static int BirthYearFromAge(int age, int month, int day, DateTime asOf)
    {
        var hasHadBirthdayThisYear = month < asOf.Month || (month == asOf.Month && day <= asOf.Day);
        return hasHadBirthdayThisYear ? asOf.Year - age : asOf.Year - age - 1;
    }

    /// <summary>
    /// Calculates approximate age from a birth year as of <see cref="FakeClock.ReferenceTime"/>, assuming a mid-year
    /// birthday (July 1).
    /// </summary>
    internal static int AgeFromBirthYear(int year) => AgeFromBirthYear(year, ReferenceDate);

    /// <summary>
    /// Calculates approximate age from a birth year as of <paramref name="asOf"/>, assuming a mid-year birthday
    /// (July 1). Uses calendar-correct <see cref="DateTime.AddYears"/> arithmetic to avoid off-by-one errors.
    /// </summary>
    internal static int AgeFromBirthYear(int year, DateTime asOf) => AgeAsOf(new DateTime(year, MidYearMonth, MidYearDay), asOf);

    /// <summary>
    /// Completed years from <paramref name="birthDate"/> to <paramref name="asOf"/>, using calendar-correct
    /// <see cref="DateTime.AddYears"/> arithmetic (a 29 February birthday falls on 28 February in common years).
    /// </summary>
    internal static int AgeAsOf(DateTime birthDate, DateTime asOf)
    {
        var age = asOf.Year - birthDate.Year;
        if (asOf < birthDate.AddYears(age))
        {
            age--;
        }

        return age;
    }
}
