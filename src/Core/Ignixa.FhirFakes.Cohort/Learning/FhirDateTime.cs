// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// A parsed FHIR <c>date</c> or <c>dateTime</c>: <c>YYYY</c>, <c>YYYY-MM</c>, <c>YYYY-MM-DD</c> or
/// <c>YYYY-MM-DDThh:mm:ss[.fff](Z|±hh:mm)</c>, on the proleptic Gregorian calendar with the engine's own arithmetic
/// (<see cref="CivilCalendar"/>), never the host's. Only the last form is an instant.
/// </summary>
/// <param name="Year">The year, 1–9999.</param>
/// <param name="Month">The month, 1–12, or 0 when the value has year precision.</param>
/// <param name="Day">The day of month, or 0 when the value has year or month precision.</param>
/// <param name="EpochSeconds">The instant in UTC epoch seconds (fractional seconds truncated) when the value has a time.</param>
/// <param name="OffsetMinutes">The written UTC offset in minutes when the value has a time; otherwise 0.</param>
internal readonly record struct FhirDateTime(long Year, int Month, int Day, long? EpochSeconds, int OffsetMinutes)
{
    private const int MaxOffsetMinutes = 14 * 60;

    /// <summary>Parses <paramref name="text"/>; <see langword="false"/> when it is not a FHIR date or dateTime.</summary>
    public static bool TryParse(ReadOnlySpan<char> text, out FhirDateTime value)
    {
        value = default;
        if (!TryDigits(text, 0, 4, out int year) || year == 0)
        {
            return false;
        }

        if (text.Length == 4)
        {
            value = new FhirDateTime(year, 0, 0, null, 0);
            return true;
        }

        if (!TryLiteral(text, 4, '-') || !TryDigits(text, 5, 2, out int month) || month is < 1 or > 12)
        {
            return false;
        }

        if (text.Length == 7)
        {
            value = new FhirDateTime(year, month, 0, null, 0);
            return true;
        }

        long firstOfMonth = CivilCalendar.DaysFromCivil(year, month, 1);
        long daysInMonth = CivilCalendar.DaysFromCivil(month == 12 ? year + 1 : year, month == 12 ? 1 : month + 1, 1) - firstOfMonth;
        if (!TryLiteral(text, 7, '-') || !TryDigits(text, 8, 2, out int day) || day < 1 || day > daysInMonth)
        {
            return false;
        }

        if (text.Length == 10)
        {
            value = new FhirDateTime(year, month, day, null, 0);
            return true;
        }

        if (!TryLiteral(text, 10, 'T')
            || !TryDigits(text, 11, 2, out int hour) || hour > 23
            || !TryLiteral(text, 13, ':')
            || !TryDigits(text, 14, 2, out int minute) || minute > 59
            || !TryLiteral(text, 16, ':')
            || !TryDigits(text, 17, 2, out int second) || second > 60)
        {
            return false;
        }

        int position = 19;
        if (TryLiteral(text, position, '.'))
        {
            int fractionStart = ++position;
            while (position < text.Length && char.IsAsciiDigit(text[position]))
            {
                position++;
            }

            if (position == fractionStart)
            {
                return false;
            }
        }

        if (!TryOffset(text[position..], out int offsetMinutes))
        {
            return false;
        }

        long localSeconds = (((firstOfMonth + day - 1) * CivilCalendar.SecondsPerDay) + (hour * 3600L) + (minute * 60L)) + second;
        value = new FhirDateTime(year, month, day, localSeconds - (offsetMinutes * 60L), offsetMinutes);
        return true;
    }

    private static bool TryOffset(ReadOnlySpan<char> text, out int offsetMinutes)
    {
        offsetMinutes = 0;
        if (text is "Z")
        {
            return true;
        }

        if (text.Length != 6
            || text[0] is not ('+' or '-')
            || !TryDigits(text, 1, 2, out int hours)
            || !TryLiteral(text, 3, ':')
            || !TryDigits(text, 4, 2, out int minutes)
            || minutes > 59)
        {
            return false;
        }

        int magnitude = (hours * 60) + minutes;
        offsetMinutes = text[0] == '-' ? -magnitude : magnitude;
        return magnitude <= MaxOffsetMinutes;
    }

    private static bool TryLiteral(ReadOnlySpan<char> text, int position, char literal) => position < text.Length && text[position] == literal;

    private static bool TryDigits(ReadOnlySpan<char> text, int start, int count, out int value)
    {
        value = 0;
        if (text.Length < start + count)
        {
            return false;
        }

        foreach (char digit in text.Slice(start, count))
        {
            if (!char.IsAsciiDigit(digit))
            {
                return false;
            }

            value = (value * 10) + (digit - '0');
        }

        return true;
    }
}
