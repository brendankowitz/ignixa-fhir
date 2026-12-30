// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;

namespace Ignixa.FhirPath;

/// <summary>
/// Makes caller-controlled text (expression text, paths) safe to write to a log: control characters, line and
/// paragraph separators and bidirectional formatting characters cannot forge or disguise log lines, and the length
/// is bounded.
/// </summary>
/// <remarks>
/// Lives in the lowest assembly every logging library (Search, Validation, DeId, Application) already
/// references, so there is a single implementation.
/// </remarks>
public static class LogSafeText
{
    /// <summary>The default bound for expression and path text.</summary>
    public const int DefaultMaxLength = 200;

    /// <summary>
    /// Replaces every unsafe character (see <see cref="IsUnsafe"/>) with a space and every unpaired surrogate with
    /// U+FFFD so the result is valid UTF-16, and truncates to <paramref name="maxLength"/> UTF-16 units without
    /// splitting a surrogate pair. A truncated value ends with a marker naming how many units were dropped.
    /// </summary>
    /// <param name="value">The text; <see langword="null"/> is returned unchanged.</param>
    /// <param name="maxLength">The longest text to keep; must be positive.</param>
    public static string? Sanitize(string? value, int maxLength = DefaultMaxLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 1);
        if (value is null)
        {
            return null;
        }

        var keep = value.Length;
        if (keep > maxLength)
        {
            keep = maxLength;
            if (char.IsSurrogatePair(value[keep - 1], value[keep]))
            {
                keep--;
            }
        }

        var builder = new StringBuilder(keep + 32);
        for (var i = 0; i < keep; i++)
        {
            var c = value[i];
            if (i + 1 < keep && char.IsSurrogatePair(c, value[i + 1]))
            {
                builder.Append(c).Append(value[++i]);
                continue;
            }

            builder.Append(char.IsSurrogate(c) ? '\uFFFD' : IsUnsafe(c) ? ' ' : c);
        }

        if (keep < value.Length)
        {
            builder.Append("...[").Append(value.Length - keep).Append(" more characters]");
        }

        return builder.ToString();
    }

    /// <summary>
    /// True for characters that can break or disguise a log line: C0/C1 controls, the Unicode line and paragraph
    /// separators (U+2028, U+2029), and the bidirectional formatting characters (U+061C, U+200E, U+200F,
    /// U+202A-U+202E, U+2066-U+2069), which reorder how the rest of the line displays.
    /// </summary>
    public static bool IsUnsafe(char c) =>
        char.IsControl(c)
        || c is '\u2028' or '\u2029' or '\u061C' or '\u200E' or '\u200F'
        || c is >= '\u202A' and <= '\u202E'
        || c is >= '\u2066' and <= '\u2069';

    /// <summary>
    /// Describes an exception and its inner exceptions by type and stack trace only, for logging a failure whose
    /// messages can quote request or resource values.
    /// </summary>
    /// <param name="exception">The exception to describe.</param>
    public static string DescribeWithoutMessages(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var builder = new StringBuilder();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (builder.Length > 0)
            {
                builder.Append(" ---> ");
            }

            builder.Append(current.GetType().FullName).Append(Environment.NewLine).Append(current.StackTrace);
        }

        return builder.ToString();
    }
}
