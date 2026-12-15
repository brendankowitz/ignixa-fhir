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
}