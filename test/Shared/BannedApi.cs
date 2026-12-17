// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.RegularExpressions;

namespace Ignixa.Tests.Shared;

/// <summary>
/// An API a source guard bans, matched per line; <see cref="ExemptFile"/> is the one repo-relative file allowed to use it.
/// </summary>
internal sealed record BannedApi(string Name, Regex Pattern, string? ExemptFile = null)
{
    /// <summary>
    /// Bans <paramref name="literal"/> verbatim. A <c>Math</c> member is matched only when <c>Math</c> is not the tail of
    /// a longer identifier, so the deterministic <c>DeterministicMath.Log</c> is allowed while <c>Math.Log</c> and
    /// <c>System.Math.Log</c> are not.
    /// </summary>
    public static BannedApi Literal(string literal, string? exemptFile = null) =>
        Matching(literal, literal.StartsWith("Math", StringComparison.Ordinal) ? @"(?<!\w)" + Regex.Escape(literal) : Regex.Escape(literal), exemptFile);

    /// <summary>Bans lines matching <paramref name="pattern"/>, a culture-invariant regular expression.</summary>
    public static BannedApi Matching(string name, string pattern, string? exemptFile = null) =>
        new(name, new Regex(pattern, RegexOptions.CultureInvariant), exemptFile);
}