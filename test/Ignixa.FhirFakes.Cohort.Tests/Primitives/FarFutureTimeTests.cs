// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using Ignixa.FhirFakes.Cohort.Primitives;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Primitives;

/// <summary>
/// Review Focus #5: century leap-year rules and the US DST rule must hold far beyond the range any
/// host time-zone database covers.
/// </summary>
public class FarFutureTimeTests
{
    private const long Year2110StartUtc = 4417977600;
    private const long Year2201StartUtc = 7289654400;
    private const long SecondsPerHour = 3600;
    private const long SecondsPerDay = 86400;

    [Fact]
    public void GivenLeapDay2000_WhenSecond_ThenEasternPreviousEvening() => W(951782400, TimePrecision.Second).ShouldBe("2000-02-28T19:00:00-05:00");

    [Fact]
    public void GivenNonLeap2100_WhenPlusOneDay_ThenMarchFirst() => W(4107499200 + 86400, TimePrecision.Day).ShouldBe("2100-03-01");

    [Fact]
    public void GivenNonLeap2200_WhenPlusOneDay_ThenMarchFirst() => W(7263172800 + 86400, TimePrecision.Day).ShouldBe("2200-03-01");

    [Fact]
    public void GivenLeap2400_WhenPlusOneDay_ThenStillFeb29() => W(13574563200 + 86400, TimePrecision.Second).ShouldBe("2400-02-29T19:00:00-05:00");

    [Theory]
    [InlineData((int)TimePrecision.Day, "2100-02-28")]
    [InlineData((int)TimePrecision.Month, "2100-02")]
    [InlineData((int)TimePrecision.Year, "2100")]
    public void GivenPrecision_WhenWritten_ThenLocalDatePrefix(int p, string e) => W(4107499200, (TimePrecision)p).ShouldBe(e);

    [Theory]
    [InlineData(4419230400, -300)]
    [InlineData(4433659200, -240)]
    [InlineData(7259371200, -300)]
    [InlineData(7273800000, -240)]
    public void GivenFarFutureInstant_WhenOffset_ThenRule(long e, int m) => UsEasternTime.OffsetMinutes(e).ShouldBe(m);

    [Theory]
    [InlineData(1173596400, 1194156000)]
    [InlineData(4423791600, 4444351200)]
    [InlineData(7263932400, 7284492000)]
    public void GivenDstBoundaries_WhenCrossed_ThenOffsetFlips(long start, long end)
    {
        UsEasternTime.OffsetMinutes(start - 1).ShouldBe(-300);
        UsEasternTime.OffsetMinutes(start).ShouldBe(-240);
        UsEasternTime.OffsetMinutes(end - 1).ShouldBe(-240);
        UsEasternTime.OffsetMinutes(end).ShouldBe(-300);
    }

    [Fact]
    public void GivenEveryYear2110To2200_WhenScannedHourly_ThenOneSundaySpringForwardAndFallBackPerYear()
    {
        // Arrange: transitions fall on whole UTC hours, so comparing each hour with the second before it finds every flip.
        List<long> flips = [];

        // Act
        for (long t = Year2110StartUtc; t < Year2201StartUtc; t += SecondsPerHour)
        {
            if (UsEasternTime.OffsetMinutes(t) != UsEasternTime.OffsetMinutes(t - 1))
            {
                flips.Add(t);
            }
        }

        // Assert
        flips.Count.ShouldBe(2 * 91);
        for (int i = 0; i < flips.Count; i += 2)
        {
            int year = 2110 + (i / 2);
            AssertTransition(flips[i], year, "03", 8, 14, "T03:00:00-04:00");
            AssertTransition(flips[i + 1], year, "11", 1, 7, "T01:00:00-05:00");
        }
    }

    private static void AssertTransition(long instant, int year, string month, int firstDay, int lastDay, string localTimeAndOffset)
    {
        string text = W(instant, TimePrecision.Second);
        text[..8].ShouldBe($"{year:D4}-{month}-", text);
        int day = int.Parse(text[8..10], CultureInfo.InvariantCulture);
        day.ShouldBeInRange(firstDay, lastDay, text);
        text[10..].ShouldBe(localTimeAndOffset, text);

        // 1970-01-01 was a Thursday; 06:00Z and 07:00Z fall on the same calendar day in UTC and Eastern.
        (((instant / SecondsPerDay) + 4) % 7).ShouldBe(0, $"{text} is not a Sunday");
    }

    private static string W(long epochSeconds, TimePrecision precision)
    {
        Span<byte> buffer = stackalloc byte[32];
        int written = IsoInstantWriter.Write(epochSeconds, precision, buffer);
        return Encoding.ASCII.GetString(buffer[..written]);
    }
}
