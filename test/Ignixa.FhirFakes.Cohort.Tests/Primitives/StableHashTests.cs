// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Primitives;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Primitives;

public class StableHashTests
{
    [Fact]
    public void GivenGoldenRatio_WhenMix_ThenSplitMixVector() => StableHash.Mix(0x9E3779B97F4A7C15UL).ShouldBe(0xE220A8397B1DCDAFUL);

    [Fact]
    public void GivenStateZero_WhenSplitMixSequence_ThenKnownValues()
    {
        // Arrange
        ulong s = 0;
        ulong[] got = new ulong[3];

        // Act
        for (int i = 0; i < 3; i++)
        {
            s = unchecked(s + 0x9E3779B97F4A7C15UL);
            got[i] = StableHash.Mix(s);
        }

        // Assert
        got.ShouldBe([0xE220A8397B1DCDAFUL, 0x6E789E6AA1B965F4UL, 0x06C45D188009454FUL]);
    }

    [Fact]
    public void GivenSameInput_WhenHashedTwice_ThenEqual()
    {
        StableHash.Hash128("acute-care"u8, 42).ShouldBe(StableHash.Hash128("acute-care"u8, 42));
        StableHash.Hash64("acute-care"u8, 42).ShouldBe(StableHash.Hash64("acute-care"u8, 42));
    }

    [Fact]
    public void GivenDifferentSeeds_WhenHashed_ThenDiffer()
    {
        StableHash.Hash128("acute-care"u8, 42).ShouldNotBe(StableHash.Hash128("acute-care"u8, 43));
        StableHash.Hash64("acute-care"u8, 42).ShouldNotBe(StableHash.Hash64("acute-care"u8, 43));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("héllo wörld ✓ 𝄞")]
    public void GivenString_WhenHash64_ThenEqualsHashOfUtf8Bytes(string text) =>
        StableHash.Hash64(text, 7).ShouldBe(StableHash.Hash64(Encoding.UTF8.GetBytes(text), 7));

    [Fact]
    public void GivenAbc_WhenHash64String_ThenEqualsUtf8Literal() => StableHash.Hash64("abc", 5).ShouldBe(StableHash.Hash64("abc"u8, 5));

    [Fact]
    public void GivenLongString_WhenHash64_ThenEqualsHashOfUtf8Bytes()
    {
        // Arrange
        string text = string.Concat(Enumerable.Repeat("long-key-é-", 500));

        // Act
        ulong hash = StableHash.Hash64(text, 11);

        // Assert
        hash.ShouldBe(StableHash.Hash64(Encoding.UTF8.GetBytes(text), 11));
    }

    [Fact]
    public void GivenTenThousandDistinctStrings_WhenHash64_ThenAllDistinct()
    {
        // Act
        int distinct = Enumerable.Range(0, 10_000).Select(i => StableHash.Hash64($"key-{i}", 42)).Distinct().Count();

        // Assert
        distinct.ShouldBe(10_000);
    }

    [Fact]
    public void GivenZeroPaddedTails_WhenHash128_ThenLengthDistinguishes()
    {
        // Arrange
        byte[][] inputs = [.. Enumerable.Range(0, 18).Select(n => new byte[n])];

        // Act
        int distinct = inputs.Select(b => StableHash.Hash128(b, 0)).Distinct().Count();

        // Assert
        distinct.ShouldBe(inputs.Length);
    }

    [Fact]
    public void GivenSingleBitFlip_WhenHash128_ThenBothHalvesChange()
    {
        // Arrange
        byte[] a = Encoding.UTF8.GetBytes("patient-0000001/encounter-01");
        byte[] b = (byte[])a.Clone();
        b[^1] ^= 1;

        // Act
        UInt128 ha = StableHash.Hash128(a, 0);
        UInt128 hb = StableHash.Hash128(b, 0);

        // Assert
        ((ulong)ha).ShouldNotBe((ulong)hb);
        ((ulong)(ha >> 64)).ShouldNotBe((ulong)(hb >> 64));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(4000)]
    public void GivenWarmedUp_WhenHash64String_ThenNoAllocation(int length)
    {
        // Arrange
        string text = new('x', length);
        StableHash.Hash64(text, 1);

        // Act
        long before = GC.GetAllocatedBytesForCurrentThread();
        StableHash.Hash64(text, 1);
        long after = GC.GetAllocatedBytesForCurrentThread();

        // Assert
        (after - before).ShouldBe(0);
    }
}
