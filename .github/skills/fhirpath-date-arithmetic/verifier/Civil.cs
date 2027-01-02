using System.Globalization;

namespace Ignixa.FhirPathDateArithmeticVerifier;

/// <summary>
/// A wall-clock reading in the proleptic Gregorian calendar. Whole-number arithmetic only; it deliberately does not
/// use <see cref="System.DateTime"/>, which is what the code under test is built on.
/// </summary>
internal readonly record struct Civil(long Year, int Month, int Day, long MillisecondOfDay)
{
    public const long MillisecondsPerDay = 86_400_000;

    public bool InRange => Year is >= 1 and <= 9999;

    public static int DaysInMonth(long year, int month) => month switch
    {
        2 => (year % 4 == 0 && year % 100 != 0) || year % 400 == 0 ? 29 : 28,
        4 or 6 or 9 or 11 => 30,
        _ => 31
    };

    public Civil AddMonths(long months)
    {
        var total = (Year * 12) + (Month - 1) + months;
        var year = Math.DivRem(total, 12, out var month);
        return this with { Year = year, Month = (int)month + 1, Day = Math.Min(Day, DaysInMonth(year, (int)month + 1)) };
    }

    public Civil AddMilliseconds(long milliseconds)
    {
        var total = MillisecondOfDay + milliseconds;
        var days = (long)Math.Floor((decimal)total / MillisecondsPerDay);
        return AddDays(days) with { MillisecondOfDay = total - (days * MillisecondsPerDay) };
    }

    // Steps a month at a time, so the calendar rule is DaysInMonth and nothing else.
    public Civil AddDays(long days)
    {
        var (year, month, day) = (Year, Month, Day + days);
        while (day > DaysInMonth(year, month) && year <= 9999)
        {
            day -= DaysInMonth(year, month);
            (year, month) = month == 12 ? (year + 1, 1) : (year, month + 1);
        }

        while (day < 1 && year >= 1)
        {
            (year, month) = month == 1 ? (year - 1, 12) : (year, month - 1);
            day += DaysInMonth(year, month);
        }

        return this with { Year = year, Month = month, Day = (int)Math.Clamp(day, 1, 31) };
    }

    /// <summary>Writes the reading at a precision, without a time zone.</summary>
    public string Format(Kind kind, Tier precision)
    {
        var date = string.Create(CultureInfo.InvariantCulture, $"{Year:0000}-{Month:00}-{Day:00}");
        var (hour, minute) = (MillisecondOfDay / 3_600_000, MillisecondOfDay / 60_000 % 60);
        var (second, fraction) = (MillisecondOfDay / 1000 % 60, MillisecondOfDay % 1000);
        var time = string.Create(CultureInfo.InvariantCulture, $"{hour:00}:{minute:00}:{second:00}.{fraction:000}");
        var length = precision switch { Tier.Hour => 2, Tier.Minute => 5, Tier.Second => 8, _ => 12 };

        return precision switch
        {
            Tier.Year => date[..4],
            Tier.Month => date[..7],
            Tier.Day => date,
            _ => (kind == Kind.Time ? string.Empty : date + "T") + time[..length]
        };
    }
}
