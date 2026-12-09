// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Generation;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Determinism;

public class FakeClockTests
{
    private static readonly DateTimeOffset Instant = new(2024, 6, 1, 12, 30, 0, TimeSpan.Zero);

    [Fact]
    public void GivenClocksFrozenAtTheSameInstant_WhenCompared_ThenEqual()
    {
        // Act
        TimeProvider first = FakeClock.At(Instant);
        TimeProvider second = FakeClock.At(Instant.ToOffset(TimeSpan.FromHours(5)));

        // Assert
        second.ShouldBe(first);
        second.GetHashCode().ShouldBe(first.GetHashCode());
        FakeClock.At(FakeClock.ReferenceTime).ShouldBe(FakeClock.Reference);
        FakeClock.At(Instant.AddTicks(1)).ShouldNotBe(first);
    }

    [Fact]
    public void GivenOptionsWithEqualClocks_WhenCompared_ThenEqual() =>
        new FakeGenerationOptions { Seed = 3, Clock = FakeClock.At(Instant) }
            .ShouldBe(new FakeGenerationOptions { Seed = 3, Clock = FakeClock.At(Instant) });

    [Fact]
    public void GivenFrozenClock_WhenFormatted_ThenIso8601Instant() =>
        FakeClock.Reference.ToString().ShouldBe("2025-01-01T00:00:00.0000000+00:00");
}
