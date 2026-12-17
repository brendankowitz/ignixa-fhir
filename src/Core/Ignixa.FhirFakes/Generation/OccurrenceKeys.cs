// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;

namespace Ignixa.FhirFakes.Generation;

/// <summary>
/// Numbers sibling entropy keys by occurrence (<c>key#0</c>, <c>key#1</c>, ...), so siblings that share a key get
/// distinct scopes while a sibling with a different key never shifts their numbering. Create one per sibling list.
/// </summary>
internal sealed class OccurrenceKeys
{
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns <paramref name="key"/> suffixed with the number of earlier calls for the same key.
    /// </summary>
    public string Next(string key)
    {
        _counts.TryGetValue(key, out var occurrence);
        _counts[key] = occurrence + 1;
        return key + "#" + occurrence.ToString(CultureInfo.InvariantCulture);
    }
}
