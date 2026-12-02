// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Learning;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

public class FhirDateTimeTests
{
    [Theory]
    [InlineData("2150-01-01T08:00:00Z", 2150, 1, 1, 8, 0, 0, 0)]
    [InlineData("2150-01-01T08:00:00.123-05:00", 2150, 1, 1, 8, 0, 0, -300)]
    [InlineData("2150-07-04T23:59:60-04:00", 2150, 7, 4, 23, 59, 60, -240)]
    [InlineData("2150-01-01T08:00:00+05:30", 2150, 1, 1, 8, 0, 0, 330)]
    [InlineData("2150-01-01T08:00:00+14:00", 2150, 1, 1, 8, 0, 0, 840)]
    [InlineData("2150-01-01T08:00:00-14:00", 2150, 1, 1, 8, 0, 0, -840)]
    [InlineData("2148-02-29T12:00:00Z", 2148, 2, 29, 12, 0, 0, 0)]
    [InlineData("2000-02-29T00:00:00Z", 2000, 2, 29, 0, 0, 0, 0)]
    [InlineData("1969-12-31T23:59:59Z", 1969, 12, 31, 23, 59, 59, 0)]
    public void GivenDateTimeWithTime_WhenParsed_ThenInstantIsTheWallClockMinusTheOffset(
        string text, int year, int month, int day, int hour, int minute, int second, int offsetMinutes)
    {
        // Arrange: the engine's calendar must agree with the BCL's proleptic Gregorian calendar (tests may use it).
        long expected = new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero).ToUnixTimeSeconds() + second - (offsetMinutes * 60L);

        // Act
        bool parsed = FhirDateTime.TryParse(text, out FhirDateTime value);

        // Assert
        parsed.ShouldBeTrue();
        value.ShouldBe(new FhirDateTime(year, month, day, expected, offsetMinutes));
    }

    [Theory]
    [InlineData("2080", 2080, 0, 0)]
    [InlineData("2080-06", 2080, 6, 0)]
    [InlineData("2080-06-30", 2080, 6, 30)]
    [InlineData("2148-02-29", 2148, 2, 29)]
    [InlineData("0001-01-01", 1, 1, 1)]
    public void GivenDateWithoutTime_WhenParsed_ThenPrecisionKeptAndNoInstant(string text, int year, int month, int day)
    {
        // Act
        bool parsed = FhirDateTime.TryParse(text, out FhirDateTime value);

        // Assert
        parsed.ShouldBeTrue();
        value.ShouldBe(new FhirDateTime(year, month, day, EpochSeconds: null, OffsetMinutes: 0));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0000")]
    [InlineData("208")]
    [InlineData("20800")]
    [InlineData("2080-6")]
    [InlineData("2080-00")]
    [InlineData("2080-13")]
    [InlineData("2080-06-00")]
    [InlineData("2080-06-31")]
    [InlineData("2100-02-29")]
    [InlineData("2080-06-01T")]
    [InlineData("2080-06-01T08:00:00")]
    [InlineData("2080-06-01T08:00Z")]
    [InlineData("2080-06-01T24:00:00Z")]
    [InlineData("2080-06-01T08:60:00Z")]
    [InlineData("2080-06-01T08:00:61Z")]
    [InlineData("2080-06-01T08:00:00.Z")]
    [InlineData("2080-06-01T08:00:00+0500")]
    [InlineData("2080-06-01T08:00:00+14:30")]
    [InlineData("2080-06-01T08:00:00+05:60")]
    [InlineData("2080-06-01T08:00:00z")]
    [InlineData("2080-06-01 08:00:00Z")]
    [InlineData("2080-06-01T08:00:00Z ")]
    [InlineData("yesterday")]
    public void GivenTextThatIsNotAFhirDateOrDateTime_WhenParsed_ThenFalse(string text) =>
        FhirDateTime.TryParse(text, out _).ShouldBeFalse();
}
