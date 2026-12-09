// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json.Nodes;

namespace Ignixa.FhirFakes;

/// <summary>
/// Formats FHIR <c>date</c> values (<c>yyyy-MM-dd</c>, invariant culture) and date-only <c>Period</c> JSON.
/// </summary>
internal static class FhirDates
{
    public static string Date(DateTime value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// A Period holding the dates given, start before end; an absent bound is omitted.
    /// </summary>
    public static JsonObject Period(DateTime? start, DateTime? end)
    {
        var period = new JsonObject();
        if (start is { } startValue)
        {
            period["start"] = Date(startValue);
        }

        if (end is { } endValue)
        {
            period["end"] = Date(endValue);
        }

        return period;
    }
}
