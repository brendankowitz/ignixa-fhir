// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirPath.Evaluation.Functions;

/// <summary>
/// An upper bound on the length of the text <c>replaceMatches()</c> will build, counted as its matches are found.
/// </summary>
/// <remarks>
/// <para>
/// Only output that is already decided is counted: the input between two matches, the most each match can expand
/// to, and - once the last match is known - the unmatched tail. Every part is non-negative, so the bound never
/// decreases and a limit it has passed stays passed: a caller can refuse at the first match that takes it over,
/// rather than after walking them all. Starting from the input's length and adjusting per match cannot do that,
/// because a replacement shorter than its match brings such a total back down.
/// </para>
/// <para>
/// Additions saturate at <see cref="long.MaxValue"/>. One expansion bound is a product of reference counts and
/// input lengths, and nothing ties the configurable limits together tightly enough to keep a sum of them inside a
/// <see cref="long"/>; a wrapped total would be negative and pass every limit.
/// </para>
/// </remarks>
internal struct ReplacementLengthBound
{
    private int _position;

    /// <summary>The bound so far, at most <see cref="long.MaxValue"/>.</summary>
    public long Length { get; private set; }

    /// <summary>
    /// Counts the input between the previous match and this one, and this match's expansion.
    /// </summary>
    /// <param name="matchIndex">Where the match starts; matches arrive left to right.</param>
    /// <param name="matchLength">The match's length.</param>
    /// <param name="maxExpansionLength">The longest text the match can be replaced with.</param>
    public void AddMatch(int matchIndex, int matchLength, long maxExpansionLength)
    {
        Add(matchIndex - _position);
        Add(maxExpansionLength);
        _position = matchIndex + matchLength;
    }

    /// <summary>
    /// Counts the input after the last match, which completes the bound.
    /// </summary>
    /// <param name="inputLength">The input's length.</param>
    public void AddTail(int inputLength) => Add(inputLength - _position);

    private void Add(long length) => Length = length > long.MaxValue - Length ? long.MaxValue : Length + length;
}
