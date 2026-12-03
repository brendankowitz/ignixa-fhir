// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Shouldly;
using Ignixa.FhirFakes;
using Ignixa.FhirFakes.Generation;
using Xunit;

namespace Ignixa.FhirFakes.Tests;

/// <summary>
/// Unit tests for AgeHelper.
/// </summary>
public class AgeHelperTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(30)]
    [InlineData(65)]
    public void GivenBirthdayAlreadyPassedThisYear_WhenSolvingBirthYear_ThenComputedAgeIsExact(int age)
    {
        // A month/day on-or-before today already happened this year (has-had-birthday branch).
        var today = new DateTime(2025, 6, 15);
        var (month, day) = (today.Month, today.Day);

        var year = AgeHelper.BirthYearFromAge(age, month, day, today);

        AgeAsOf(new DateTime(year, month, day), today).ShouldBe(age);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(30)]
    [InlineData(65)]
    public void GivenBirthdayNotYetThisYear_WhenSolvingBirthYear_ThenComputedAgeIsExact(int age)
    {
        // A month/day strictly after today has not happened yet this year (not-yet branch).
        var today = new DateTime(2025, 6, 15);
        var (month, day) = (6, 16);

        var year = AgeHelper.BirthYearFromAge(age, month, day, today);

        AgeAsOf(new DateTime(year, month, day), today).ShouldBe(age);
    }

    [Fact]
    public void GivenNoReferenceDate_WhenSolvingBirthYear_ThenAgeIsExactAsOfReferenceTime()
    {
        var referenceDate = FakeClock.ReferenceTime.UtcDateTime;

        var year = AgeHelper.BirthYearFromAge(40, 7, 1);

        AgeAsOf(new DateTime(year, 7, 1), referenceDate).ShouldBe(40);
        AgeHelper.AgeFromBirthYear(year).ShouldBe(AgeHelper.AgeFromBirthYear(year, referenceDate));
    }

    private static int AgeAsOf(DateTime birthDate, DateTime asOf)
    {
        var age = asOf.Year - birthDate.Year;
        if (asOf < birthDate.AddYears(age))
        {
            age--;
        }

        return age;
    }
}
