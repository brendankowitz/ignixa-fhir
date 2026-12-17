// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Primitives;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Primitives;

public class CounterRngTests
{
    [Fact]
    public void GivenKey_WhenUniform_ThenTopFiftyThreeBits()
    {
        // Arrange
        var k = new RngKey(42, 7, 5, 1, 2);

        // Act
        double uniform = CounterRng.Uniform(k);

        // Assert
        uniform.ShouldBe((CounterRng.NextUInt64(k) >> 11) * (1.0 / 9007199254740992.0));
    }

    [Fact]
    public void GivenSameKey_WhenDrawnTwice_ThenEqual() =>
        CounterRng.NextUInt64(new RngKey(42, 7, 5, 1, 2)).ShouldBe(CounterRng.NextUInt64(new RngKey(42, 7, 5, 1, 2)));

    [Fact]
    public void GivenDifferentSeeds_WhenDrawn_ThenDiffer() =>
        CounterRng.NextUInt64(new RngKey(42, 7, 5, 1, 2)).ShouldNotBe(CounterRng.NextUInt64(new RngKey(43, 7, 5, 1, 2)));

    [Theory]
    [InlineData(43, 7, 5, 1, 2)]
    [InlineData(42, 8, 5, 1, 2)]
    [InlineData(42, 7, 6, 1, 2)]
    [InlineData(42, 7, 5, 2, 2)]
    [InlineData(42, 7, 5, 1, 3)]
    public void GivenOneFieldChanged_WhenDrawn_ThenDiffers(ulong seed, long patient, int provider, ulong scope, ulong slot) =>
        CounterRng.NextUInt64(new RngKey(seed, patient, provider, scope, slot)).ShouldNotBe(CounterRng.NextUInt64(new RngKey(42, 7, 5, 1, 2)));

    [Fact]
    public void GivenHundredThousandSlots_WhenUniform_ThenInUnitIntervalWithMeanHalf()
    {
        // Act
        double[] draws = [.. Enumerable.Range(0, 100_000).Select(i => CounterRng.Uniform(new RngKey(42, 7, ProviderIds.Labs, 3, (ulong)i)))];

        // Assert
        draws.ShouldAllBe(d => d >= 0.0 && d < 1.0);
        draws.Average().ShouldBe(0.5, 0.005);
    }

    [Fact]
    public void GivenFrozenProviderIds_WhenRead_ThenUnchanged() =>
        new[]
        {
            ProviderIds.Skeleton, ProviderIds.Demographics, ProviderIds.Encounters, ProviderIds.Diagnoses, ProviderIds.Medications,
            ProviderIds.Labs, ProviderIds.Microbiology, ProviderIds.Charting, ProviderIds.Reference,
        }.ShouldBe([0, 1, 2, 3, 4, 5, 6, 7, 8]);
}
