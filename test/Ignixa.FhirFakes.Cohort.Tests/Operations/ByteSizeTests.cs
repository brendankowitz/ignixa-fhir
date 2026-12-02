// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Operations;

public class ByteSizeTests
{
    [Theory]
    [InlineData("1PB", 1_000_000_000_000_000)]
    [InlineData("64GB", 64_000_000_000)]
    [InlineData("256MB", 256_000_000)]
    [InlineData("1.5TB", 1_500_000_000_000)]
    [InlineData("1 PiB", 1L << 50)]
    public void GivenSize_WhenParsed_ThenBytes(string s, long e) => ByteSize.Parse(s).ShouldBe(e);

    [Theory]
    [InlineData("0", 0)]
    [InlineData("42", 42)]
    [InlineData("  42  ", 42)]
    [InlineData("42B", 42)]
    [InlineData("2 KB", 2_000)]
    [InlineData("1.5 kb", 1_500)]
    [InlineData("1kib", 1_024)]
    [InlineData("3MiB", 3L << 20)]
    [InlineData("10GB", 10_000_000_000)]
    [InlineData("2gib", 2L << 30)]
    [InlineData("1TiB", 1L << 40)]
    [InlineData("9PB", 9_000_000_000_000_000)]
    [InlineData("8191PiB", 8191L << 50)]
    [InlineData("1Kb ", 1_000)]
    public void GivenUnitsDecimalsAndCase_WhenParsed_ThenBytes(string text, long expected) =>
        ByteSize.Parse(text).ShouldBe(expected);

    [Fact]
    public void GivenFractionalByteCount_WhenParsed_ThenTruncatedTowardZero() =>
        ByteSize.Parse("1.1GiB").ShouldBe(1_181_116_006); // 1,181,116,006.4

    [Fact]
    public void GivenGarbageSize_WhenParsed_ThenFormatException() => Should.Throw<FormatException>(() => ByteSize.Parse("lots"));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("GB")]
    [InlineData("-1GB")]
    [InlineData("+1GB")]
    [InlineData("1e3")]
    [InlineData("1,000")]
    [InlineData("1_000")]
    [InlineData("1..5MB")]
    [InlineData("1 G B")]
    [InlineData("1GBs")]
    [InlineData("1EB")]
    [InlineData("NaN")]
    [InlineData(".")]
    [InlineData("0x10")]
    public void GivenMalformedSize_WhenParsed_ThenFormatException(string text) =>
        Should.Throw<FormatException>(() => ByteSize.Parse(text));

    [Theory]
    [InlineData("9223372036854775808")]
    [InlineData("10000PB")]
    [InlineData("8192PiB")]
    [InlineData("99999999999999999999999999999999999PB")]
    public void GivenSizeBeyondInt64_WhenParsed_ThenFormatException(string text) =>
        Should.Throw<FormatException>(() => ByteSize.Parse(text));

    [Fact]
    public void GivenNull_WhenParsed_ThenArgumentNullException() => Should.Throw<ArgumentNullException>(() => ByteSize.Parse(null!));
}
