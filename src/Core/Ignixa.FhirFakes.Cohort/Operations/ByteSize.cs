// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// Parses human-written byte sizes such as <c>256MB</c>, <c>1.5TB</c> or <c>1 PiB</c>.
/// </summary>
public static class ByteSize
{
    private static readonly (string Unit, long Bytes)[] Units =
    [
        ("B", 1),
        ("KB", 1_000),
        ("MB", 1_000_000),
        ("GB", 1_000_000_000),
        ("TB", 1_000_000_000_000),
        ("PB", 1_000_000_000_000_000),
        ("KiB", 1L << 10),
        ("MiB", 1L << 20),
        ("GiB", 1L << 30),
        ("TiB", 1L << 40),
        ("PiB", 1L << 50),
    ];

    /// <summary>
    /// Parses <paramref name="text"/>: a non-negative decimal number (digits with an optional <c>.</c> fraction; no
    /// sign, exponent or group separators), optional whitespace, then an optional case-insensitive unit. SI units
    /// (<c>KB</c>, <c>MB</c>, <c>GB</c>, <c>TB</c>, <c>PB</c>) are powers of 1000, binary units (<c>KiB</c> to
    /// <c>PiB</c>) powers of 1024, and no unit or <c>B</c> means bytes. Surrounding whitespace is ignored. A fractional
    /// byte count is truncated toward zero (<c>1.1GiB</c> is 1,181,116,006 bytes).
    /// </summary>
    /// <exception cref="FormatException"><paramref name="text"/> is not of that form, names an unknown unit, or the
    /// size exceeds <see cref="long.MaxValue"/> bytes.</exception>
    public static long Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        ReadOnlySpan<char> trimmed = text.AsSpan().Trim();
        int numberLength = 0;
        while (numberLength < trimmed.Length && (char.IsAsciiDigit(trimmed[numberLength]) || trimmed[numberLength] == '.'))
        {
            numberLength++;
        }

        if (!decimal.TryParse(trimmed[..numberLength], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal number))
        {
            throw Invalid(text);
        }

        long multiplier = Multiplier(trimmed[numberLength..].TrimStart()) ?? throw Invalid(text);
        decimal bytes;
        try
        {
            bytes = decimal.Truncate(number * multiplier);
        }
        catch (OverflowException exception)
        {
            throw new FormatException($"Byte size '{text}' exceeds {long.MaxValue} bytes.", exception);
        }

        if (bytes > long.MaxValue)
        {
            throw new FormatException($"Byte size '{text}' exceeds {long.MaxValue} bytes.");
        }

        return (long)bytes;
    }

    private static long? Multiplier(ReadOnlySpan<char> unit)
    {
        if (unit.IsEmpty)
        {
            return 1;
        }

        foreach ((string name, long bytes) in Units)
        {
            if (unit.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return bytes;
            }
        }

        return null;
    }

    private static FormatException Invalid(string text) =>
        new($"Byte size '{text}' is not a non-negative number with an optional unit (B, KB, MB, GB, TB, PB, KiB, MiB, GiB, TiB, PiB).");
}
