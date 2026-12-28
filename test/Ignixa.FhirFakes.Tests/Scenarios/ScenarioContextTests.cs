// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Scenarios;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Scenarios;

public class ScenarioContextTests
{
    [Fact]
    public void GivenClockWithinAYearOfMinValue_WhenConstructing_ThenThrowsArgumentOutOfRangeException()
    {
        // Arrange
        var options = new FakeGenerationOptions { Clock = FakeClock.At(new DateTimeOffset(1, 6, 1, 0, 0, 0, TimeSpan.Zero)) };

        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() => new ScenarioContext(options));
    }

    [Fact]
    public void GivenNullOrEmptyPurpose_WhenDrawing_ThenThrowsArgumentException()
    {
        // Arrange
        var context = new ScenarioContext(FakeGenerationOptions.Default);

        // Act & Assert
        Should.Throw<ArgumentNullException>(() => context.CreateRandomizer(null!));
        Should.Throw<ArgumentException>(() => context.CreateFaker(string.Empty));
        Should.Throw<ArgumentNullException>(() => context.NewId(null!));
        Should.Throw<ArgumentException>(() => context.NewId(string.Empty));
    }

    [Fact]
    public void GivenFakerPerson_WhenCreatedTwiceWithOneSeed_ThenBirthDateFollowsTheClock()
    {
        // Arrange
        var options = new FakeGenerationOptions { Seed = 3, Clock = FakeClock.At(new DateTimeOffset(1950, 6, 1, 0, 0, 0, TimeSpan.Zero)) };

        // Act
        DateTime first = new ScenarioContext(options).CreateFaker("person").Person.DateOfBirth;
        DateTime second = new ScenarioContext(options).CreateFaker("person").Person.DateOfBirth;

        // Assert: Bogus draws a birth date in the 50 years that end 20 years before its reference date
        second.ShouldBe(first);
        first.ShouldBeInRange(new DateTime(1880, 6, 1), new DateTime(1930, 6, 1));
    }
}