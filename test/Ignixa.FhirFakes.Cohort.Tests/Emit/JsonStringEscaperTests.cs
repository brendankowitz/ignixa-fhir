// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Emit;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Emit;

public class JsonStringEscaperTests
{
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a\"b\\c", "a\\\"b\\\\c")]
    [InlineData("\b\f\n\r\t", "\\b\\f\\n\\r\\t")]
    [InlineData("\u0000\u001f\u007f", "\\u0000\\u001F\\u007F")]
    [InlineData("µ°\u00a0\u2028\U0001F600</>&'+", "µ°\u00a0\u2028\U0001F600</>&'+")]
    [InlineData("", "")]
    public void GivenText_WhenWritten_ThenEscapedAsciiAndRawNonAscii(string value, string expected) =>
        Escape(value).ShouldBe(expected);

    [Fact]
    public void GivenUnpairedSurrogate_WhenWritten_ThenReplacementCharacter() =>
        Escape("a\ud800b").ShouldBe("a\ufffdb");

    [Fact]
    public void GivenAllControlCharacters_WhenWritten_ThenFitsMaxLength()
    {
        // Arrange
        string value = new(Enumerable.Range(0, 0x20).Select(c => (char)c).ToArray());

        // Act
        string escaped = Escape(value);

        // Assert
        Encoding.UTF8.GetByteCount(escaped).ShouldBeLessThanOrEqualTo(JsonStringEscaper.MaxLength(value));
        System.Text.Json.JsonSerializer.Deserialize<string>("\"" + escaped + "\"").ShouldBe(value);
    }

    [Fact]
    public void GivenDestinationShorterThanMaxLength_WhenWritten_ThenThrows() =>
        Should.Throw<ArgumentException>(() => JsonStringEscaper.Write("abc", new byte[17]));

    private static string Escape(string value)
    {
        byte[] buffer = new byte[JsonStringEscaper.MaxLength(value)];
        return Encoding.UTF8.GetString(buffer, 0, JsonStringEscaper.Write(value, buffer));
    }
}
