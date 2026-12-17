// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Primitives;

/// <summary>
/// Writes an instant as ASCII ISO 8601 text in US-Eastern local time (<see cref="UsEasternTime"/>):
/// <c>yyyy</c>, <c>yyyy-MM</c> or <c>yyyy-MM-dd</c> for the local date, or
/// <c>yyyy-MM-ddTHH:mm:ss±hh:mm</c> for <see cref="TimePrecision.Second"/>.
/// </summary>
internal static class IsoInstantWriter
{
    public const int DayLength = 10;

    public const int SecondLength = 25;

    // January is always standard time, so the supported range is exactly the instants whose
    // local year is 0000–9999.
    private static readonly long MinEpochSeconds = LocalNewYearUtc(0);
    private static readonly long MaxEpochSeconds = LocalNewYearUtc(10000) - 1;

    /// <summary>
    /// Writes <paramref name="epochSeconds"/> at <paramref name="precision"/> and returns the bytes
    /// written: 4, 7, <see cref="DayLength"/> or <see cref="SecondLength"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The local year is outside 0000–9999, or
    /// <paramref name="precision"/> is undefined.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is too small.</exception>
    public static int Write(long epochSeconds, TimePrecision precision, Span<byte> destination)
    {
        int length = precision switch
        {
            TimePrecision.Year => 4,
            TimePrecision.Month => 7,
            TimePrecision.Day => DayLength,
            TimePrecision.Second => SecondLength,
            _ => throw new ArgumentOutOfRangeException(nameof(precision), precision, "Undefined time precision."),
        };

        if (epochSeconds < MinEpochSeconds || epochSeconds > MaxEpochSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(epochSeconds), epochSeconds, "The US-Eastern local year must be within 0000-9999.");
        }

        if (destination.Length < length)
        {
            throw new ArgumentException($"Writing at {precision} precision needs {length} bytes but the destination has {destination.Length}.", nameof(destination));
        }

        int offsetMinutes = UsEasternTime.OffsetMinutes(epochSeconds);
        (long localDay, int secondOfDay) = CivilCalendar.SplitEpochSeconds(epochSeconds + (offsetMinutes * 60L));
        (long year, int month, int day) = CivilCalendar.CivilFromDays(localDay);

        WriteDigits(destination[..4], (int)year);
        if (precision >= TimePrecision.Month)
        {
            destination[4] = (byte)'-';
            WriteDigits(destination.Slice(5, 2), month);
        }

        if (precision >= TimePrecision.Day)
        {
            destination[7] = (byte)'-';
            WriteDigits(destination.Slice(8, 2), day);
        }

        if (precision == TimePrecision.Second)
        {
            int offsetMagnitude = Math.Abs(offsetMinutes);
            destination[10] = (byte)'T';
            WriteDigits(destination.Slice(11, 2), secondOfDay / 3600);
            destination[13] = (byte)':';
            WriteDigits(destination.Slice(14, 2), secondOfDay / 60 % 60);
            destination[16] = (byte)':';
            WriteDigits(destination.Slice(17, 2), secondOfDay % 60);
            destination[19] = offsetMinutes < 0 ? (byte)'-' : (byte)'+';
            WriteDigits(destination.Slice(20, 2), offsetMagnitude / 60);
            destination[22] = (byte)':';
            WriteDigits(destination.Slice(23, 2), offsetMagnitude % 60);
        }

        return length;
    }

    private static long LocalNewYearUtc(long year) =>
        (CivilCalendar.DaysFromCivil(year, 1, 1) * CivilCalendar.SecondsPerDay) - (UsEasternTime.StandardOffsetMinutes * 60L);

    // Writes value zero-padded to exactly destination.Length digits.
    private static void WriteDigits(Span<byte> destination, int value)
    {
        for (int i = destination.Length - 1; i >= 0; i--)
        {
            destination[i] = (byte)('0' + (value % 10));
            value /= 10;
        }
    }
}
