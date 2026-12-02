// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Primitives;

/// <summary>
/// Proleptic Gregorian calendar arithmetic over days since 1970-01-01, using Howard Hinnant's
/// days_from_civil / civil_from_days integer algorithms. Every function is total over the day and
/// year ranges reachable from <see cref="long"/> epoch seconds, so no input overflows.
/// </summary>
internal static class CivilCalendar
{
    public const int SecondsPerDay = 86400;

    private const long DaysPerEra = 146097;
    private const long EpochShift = 719468;

    /// <summary>
    /// Splits epoch seconds into a day number and a second of day in [0, 86400), flooring toward
    /// negative infinity so instants before 1970 land on the correct day.
    /// </summary>
    public static (long Day, int SecondOfDay) SplitEpochSeconds(long epochSeconds)
    {
        long day = Math.DivRem(epochSeconds, SecondsPerDay, out long secondOfDay);
        if (secondOfDay < 0)
        {
            day--;
            secondOfDay += SecondsPerDay;
        }

        return (day, (int)secondOfDay);
    }

    /// <summary>
    /// Returns the day number of <paramref name="year"/>-<paramref name="month"/>-<paramref name="day"/>;
    /// the caller supplies a valid month (1–12) and day of month.
    /// </summary>
    public static long DaysFromCivil(long year, int month, int day)
    {
        long y = month <= 2 ? year - 1 : year;
        long era = (y >= 0 ? y : y - 399) / 400;
        long yearOfEra = y - (era * 400);
        long dayOfYear = (((153 * (month > 2 ? month - 3 : month + 9)) + 2) / 5) + day - 1;
        long dayOfEra = (yearOfEra * 365) + (yearOfEra / 4) - (yearOfEra / 100) + dayOfYear;
        return (era * DaysPerEra) + dayOfEra - EpochShift;
    }

    /// <summary>
    /// Returns the civil date of day number <paramref name="days"/>.
    /// </summary>
    public static (long Year, int Month, int Day) CivilFromDays(long days)
    {
        long z = days + EpochShift;
        long era = (z >= 0 ? z : z - (DaysPerEra - 1)) / DaysPerEra;
        long dayOfEra = z - (era * DaysPerEra);
        long yearOfEra = (dayOfEra - (dayOfEra / 1460) + (dayOfEra / 36524) - (dayOfEra / (DaysPerEra - 1))) / 365;
        long dayOfYear = dayOfEra - ((365 * yearOfEra) + (yearOfEra / 4) - (yearOfEra / 100));
        long monthIndex = ((5 * dayOfYear) + 2) / 153;
        int day = (int)(dayOfYear - (((153 * monthIndex) + 2) / 5) + 1);
        int month = (int)(monthIndex < 10 ? monthIndex + 3 : monthIndex - 9);
        long year = yearOfEra + (era * 400) + (month <= 2 ? 1 : 0);
        return (year, month, day);
    }
}
