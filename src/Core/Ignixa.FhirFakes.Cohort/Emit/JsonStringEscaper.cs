// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Text;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// Writes the contents of a JSON string (without the surrounding quotes) as UTF-8, escaping exactly
/// what <c>JavaScriptEncoder.UnsafeRelaxedJsonEscaping</c> escapes in ASCII: <c>"</c> and
/// <c>\</c> as <c>\"</c> and <c>\\</c>; backspace, form feed, newline, carriage return and tab as
/// <c>\b \f \n \r \t</c>; every other C0 control and DEL as <c>\u00XX</c> with upper-case hex.
/// Non-ASCII text passes through unchanged, so output never depends on the runtime's Unicode
/// tables; unpaired surrogates become U+FFFD.
/// </summary>
internal static class JsonStringEscaper
{
    private static readonly SearchValues<byte> NeedsEscape = SearchValues.Create(
    [
        0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F,
        0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x1B, 0x1C, 0x1D, 0x1E, 0x1F,
        (byte)'"', (byte)'\\', 0x7F,
    ]);

    /// <summary>
    /// The most bytes <see cref="Write"/> can need for <paramref name="value"/>: one UTF-16 unit
    /// is at most 3 UTF-8 bytes, or 6 bytes when escaped as <c>\u00XX</c>.
    /// </summary>
    public static int MaxLength(string value) => value.Length * 6;

    /// <summary>
    /// Writes <paramref name="value"/> escaped and returns the bytes written.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than
    /// <see cref="MaxLength"/>.</exception>
    public static int Write(string value, Span<byte> destination)
    {
        int maxLength = MaxLength(value);
        if (destination.Length < maxLength)
        {
            throw new ArgumentException($"Escaping needs up to {maxLength} bytes but the destination has {destination.Length}.", nameof(destination));
        }

        int length = Encoding.UTF8.GetBytes(value, destination);
        int first = destination[..length].IndexOfAny(NeedsEscape);
        return first < 0 ? length : EscapeInPlace(destination, first, length);
    }

    // Rewrites destination[first..length) back to front; each escape only grows, so the write
    // cursor never overtakes unread input. MaxLength guarantees room for the growth.
    private static int EscapeInPlace(Span<byte> destination, int first, int length)
    {
        int escapedLength = length;
        for (int i = first; i < length; i++)
        {
            escapedLength += EscapedSize(destination[i]) - 1;
        }

        int write = escapedLength;
        for (int read = length - 1; read >= first; read--)
        {
            byte b = destination[read];
            switch (EscapedSize(b))
            {
                case 1:
                    destination[--write] = b;
                    break;
                case 2:
                    destination[--write] = ShortEscape(b);
                    destination[--write] = (byte)'\\';
                    break;
                default:
                    destination[--write] = HexDigit(b & 0xF);
                    destination[--write] = HexDigit(b >> 4);
                    destination[--write] = (byte)'0';
                    destination[--write] = (byte)'0';
                    destination[--write] = (byte)'u';
                    destination[--write] = (byte)'\\';
                    break;
            }
        }

        return escapedLength;
    }

    private static int EscapedSize(byte b) => b switch
    {
        (byte)'"' or (byte)'\\' or (byte)'\b' or (byte)'\f' or (byte)'\n' or (byte)'\r' or (byte)'\t' => 2,
        < 0x20 or 0x7F => 6,
        _ => 1,
    };

    private static byte ShortEscape(byte b) => b switch
    {
        (byte)'\b' => (byte)'b',
        (byte)'\f' => (byte)'f',
        (byte)'\n' => (byte)'n',
        (byte)'\r' => (byte)'r',
        (byte)'\t' => (byte)'t',
        _ => b,
    };

    private static byte HexDigit(int nibble) => (byte)(nibble < 10 ? '0' + nibble : 'A' + nibble - 10);
}
