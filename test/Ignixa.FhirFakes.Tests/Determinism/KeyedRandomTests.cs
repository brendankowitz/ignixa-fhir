// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Determinism;

public class KeyedRandomTests
{
    [Fact]
    public void GivenKey_WhenUniform_ThenTopFiftyThreeBits()
    {
        // Arrange
        var k = new DrawKey(42, 7, 5, 1, 2);

        // Act
        double uniform = KeyedRandom.Uniform(k);

        // Assert
        uniform.ShouldBe((KeyedRandom.NextUInt64(k) >> 11) * (1.0 / 9007199254740992.0));
    }

    [Fact]
    public void GivenSameKey_WhenDrawnTwice_ThenEqual() =>
        KeyedRandom.NextUInt64(new DrawKey(42, 7, 5, 1, 2)).ShouldBe(KeyedRandom.NextUInt64(new DrawKey(42, 7, 5, 1, 2)));

    [Fact]
    public void GivenDifferentSeeds_WhenDrawn_ThenDiffer() =>
        KeyedRandom.NextUInt64(new DrawKey(42, 7, 5, 1, 2)).ShouldNotBe(KeyedRandom.NextUInt64(new DrawKey(43, 7, 5, 1, 2)));

    [Theory]
    [InlineData(43, 7, 5, 1, 2)]
    [InlineData(42, 8, 5, 1, 2)]
    [InlineData(42, 7, 6, 1, 2)]
    [InlineData(42, 7, 5, 2, 2)]
    [InlineData(42, 7, 5, 1, 3)]
    public void GivenOneFieldChanged_WhenDrawn_ThenDiffers(ulong seed, long entity, int stream, ulong scope, ulong slot) =>
        KeyedRandom.NextUInt64(new DrawKey(seed, entity, stream, scope, slot)).ShouldNotBe(KeyedRandom.NextUInt64(new DrawKey(42, 7, 5, 1, 2)));

    [Fact]
    public void GivenHundredThousandSlots_WhenUniform_ThenInUnitIntervalWithMeanHalf()
    {
        // Act
        double[] draws = [.. Enumerable.Range(0, 100_000).Select(i => KeyedRandom.Uniform(new DrawKey(42, 7, 5, 3, (ulong)i)))];

        // Assert
        draws.ShouldAllBe(d => d >= 0.0 && d < 1.0);
        draws.Average().ShouldBe(0.5, 0.005);
    }}
