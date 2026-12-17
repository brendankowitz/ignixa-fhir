// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// Maps a length of stay to its topology LOS bin. Bins are ordered by <see cref="LosBin.UpperDays"/>
/// ascending with the open-ended bin last; a stay belongs to the first bin whose exclusive upper bound
/// exceeds it, so a stay of exactly a bound's length falls in the next bin.
/// </summary>
/// <remarks>Expects bins that passed model validation: distinct positive bounds and exactly one open-ended bin.</remarks>
internal sealed class LosBinner
{
    private readonly string[] _names;

    // Upper bounds in the same order as _names; the open-ended bin's is +∞.
    private readonly double[] _upperDays;

    public LosBinner(IReadOnlyDictionary<string, LosBin> bins)
    {
        ArgumentNullException.ThrowIfNull(bins);
        KeyValuePair<string, LosBin>[] ordered = [.. bins.OrderBy(bin => bin.Value.UpperDays ?? double.PositiveInfinity)];
        _names = [.. ordered.Select(bin => bin.Key)];
        _upperDays = [.. ordered.Select(bin => bin.Value.UpperDays ?? double.PositiveInfinity)];
    }

    /// <summary>Returns the name of the bin <paramref name="losDays"/> falls in.</summary>
    public string Bin(double losDays)
    {
        for (int i = 0; i < _upperDays.Length - 1; i++)
        {
            if (losDays < _upperDays[i])
            {
                return _names[i];
            }
        }

        return _names[^1];
    }
}
