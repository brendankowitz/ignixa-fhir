// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Primitives;

public class UsEasternTimeTests
{
    private const long Year2008StartUtc = 1199145600;
    private const long Year2038StartUtc = 2145916800;
    private const long SecondsPerHour = 3600;
    private const long FirstSupportedInstant = -62167201200;
    private const long LastSupportedInstant = 253402318799;

    [Theory]
    [InlineData((int)TimePrecision.Year, 4)]
    [InlineData((int)TimePrecision.Month, 7)]
    [InlineData((int)TimePrecision.Day, 10)]
    [InlineData((int)TimePrecision.Second, 25)]
    public void GivenPrecision_WhenWritten_ThenReturnsFixedLength(int precision, int expected) =>
        IsoInstantWriter.Write(1194156000, (TimePrecision)precision, new byte[32]).ShouldBe(expected);

    [Fact]
    public void GivenSummerInstant_WhenSecond_ThenDaylightOffset() => W(1183291200, TimePrecision.Second).ShouldBe("2007-07-01T08:00:00-04:00");

    [Theory]
    [InlineData("2007-07-01T08:00:00-04:00", "2007-07-01T00:00:00-04:00")]
    [InlineData("2007-01-15T23:59:59-05:00", "2007-01-15T00:00:00-05:00")]
    [InlineData("2007-01-15T00:00:00-05:00", "2007-01-15T00:00:00-05:00")]
    [InlineData("2007-03-11T01:59:59-05:00", "2007-03-11T00:00:00-05:00")]
    [InlineData("2007-03-11T03:00:00-04:00", "2007-03-11T00:00:00-05:00")]
    [InlineData("2007-03-11T23:30:00-04:00", "2007-03-11T00:00:00-05:00")]
    [InlineData("2007-11-04T01:30:00-04:00", "2007-11-04T00:00:00-04:00")]
    [InlineData("2007-11-04T01:30:00-05:00", "2007-11-04T00:00:00-04:00")]
    [InlineData("2007-11-04T23:30:00-05:00", "2007-11-04T00:00:00-04:00")]
    [InlineData("2150-03-08T10:00:00-04:00", "2150-03-08T00:00:00-05:00")]
    [InlineData("2200-12-31T23:59:59-05:00", "2200-12-31T00:00:00-05:00")]
    public void GivenInstant_WhenLocalMidnight_ThenStartOfItsLocalDay(string instant, string expected) =>
        W(UsEasternTime.LocalMidnight(DateTimeOffset.Parse(instant, CultureInfo.InvariantCulture).ToUnixTimeSeconds()), TimePrecision.Second).ShouldBe(expected);

    [Theory]
    [InlineData(-1, "1969-12-31T18:59:59-05:00")]
    [InlineData(-86400, "1969-12-30T19:00:00-05:00")]
    [InlineData(0, "1969-12-31T19:00:00-05:00")]
    public void GivenInstantAtOrBeforeEpoch_WhenSecond_ThenFloorDivision(long epochSeconds, string expected) =>
        W(epochSeconds, TimePrecision.Second).ShouldBe(expected);

    [Fact]
    public void GivenFirstSupportedInstant_WhenSecond_ThenYearZero() => W(FirstSupportedInstant, TimePrecision.Second).ShouldBe("0000-01-01T00:00:00-05:00");

    [Fact]
    public void GivenLastSupportedInstant_WhenSecond_ThenYear9999() => W(LastSupportedInstant, TimePrecision.Second).ShouldBe("9999-12-31T23:59:59-05:00");

    [Theory]
    [InlineData(FirstSupportedInstant - 1)]
    [InlineData(LastSupportedInstant + 1)]
    [InlineData(long.MinValue)]
    [InlineData(long.MaxValue)]
    public void GivenLocalYearOutsideFourDigits_WhenWritten_ThenArgumentOutOfRange(long epochSeconds) =>
        Should.Throw<ArgumentOutOfRangeException>(() => IsoInstantWriter.Write(epochSeconds, TimePrecision.Year, new byte[32])).ParamName.ShouldBe("epochSeconds");

    [Theory]
    [InlineData((int)TimePrecision.Year, 3)]
    [InlineData((int)TimePrecision.Month, 6)]
    [InlineData((int)TimePrecision.Day, 9)]
    [InlineData((int)TimePrecision.Second, 24)]
    public void GivenDestinationTooSmall_WhenWritten_ThenArgumentException(int precision, int length) =>
        Should.Throw<ArgumentException>(() => IsoInstantWriter.Write(1194156000, (TimePrecision)precision, new byte[length])).ParamName.ShouldBe("destination");

    [Fact]
    public void GivenUndefinedPrecision_WhenWritten_ThenArgumentOutOfRange() =>
        Should.Throw<ArgumentOutOfRangeException>(() => IsoInstantWriter.Write(0, (TimePrecision)99, new byte[32])).ParamName.ShouldBe("precision");

    [Theory]
    [InlineData(long.MinValue)]
    [InlineData(long.MaxValue)]
    public void GivenExtremeInstant_WhenOffset_ThenRuleStillApplies(long epochSeconds) =>
        UsEasternTime.OffsetMinutes(epochSeconds).ShouldBeOneOf(-300, -240);

    [SkippableFact]
    public void GivenHashDrawnInstants2008To2037_WhenOffset_ThenMatchesHostTimeZone()
    {
        // Arrange
        TimeZoneInfo zone = FindNewYorkOrSkip();
        ulong span = (ulong)(Year2038StartUtc - Year2008StartUtc);

        // Act
        List<string> mismatches = [];
        for (ulong i = 0; i < 10_000; i++)
        {
            long instant = Year2008StartUtc + (long)(StableHash.Mix(i) % span);
            CollectMismatch(zone, instant, mismatches);
        }

        // Assert
        mismatches.ShouldBeEmpty();
    }

    [SkippableFact]
    public void GivenEveryHourAndPrecedingSecond2008To2037_WhenOffset_ThenMatchesHostTimeZone()
    {
        // Arrange: every transition falls on a whole UTC hour, so this pins each boundary to the second.
        TimeZoneInfo zone = FindNewYorkOrSkip();

        // Act
        List<string> mismatches = [];
        for (long hour = Year2008StartUtc; hour < Year2038StartUtc; hour += SecondsPerHour)
        {
            CollectMismatch(zone, hour - 1, mismatches);
            CollectMismatch(zone, hour, mismatches);
        }

        // Assert
        mismatches.ShouldBeEmpty();
    }

    private static TimeZoneInfo FindNewYorkOrSkip()
    {
        bool found = TimeZoneInfo.TryFindSystemTimeZoneById("America/New_York", out TimeZoneInfo? zone);
        Skip.IfNot(found, "Time zone 'America/New_York' is unavailable on this host; the US-Eastern cross-check cannot run.");
        return zone!;
    }

    private static void CollectMismatch(TimeZoneInfo zone, long instant, List<string> mismatches)
    {
        int expected = (int)zone.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(instant)).TotalMinutes;
        int actual = UsEasternTime.OffsetMinutes(instant);
        if (actual != expected)
        {
            mismatches.Add($"{instant}: expected {expected}, got {actual}");
        }
    }

    private static string W(long epochSeconds, TimePrecision precision)
    {
        Span<byte> buffer = stackalloc byte[32];
        int written = IsoInstantWriter.Write(epochSeconds, precision, buffer);
        return Encoding.ASCII.GetString(buffer[..written]);
    }
}
