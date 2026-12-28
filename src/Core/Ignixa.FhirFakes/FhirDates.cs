// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json.Nodes;

namespace Ignixa.FhirFakes;

/// <summary>
/// Formats FHIR <c>date</c> values (<c>yyyy-MM-dd</c>, invariant culture), <c>dateTime</c> and <c>instant</c> values with a
/// time, and date-only <c>Period</c> JSON.
/// </summary>
internal static class FhirDates
{
    public static string Date(DateTime value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// A <c>dateTime</c> or <c>instant</c> with a time, which FHIR requires to carry a time zone: a value whose kind is
    /// unspecified is written as UTC.
    /// </summary>
    public static string Instant(DateTime value) =>
        (value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value)
            .ToString("O", CultureInfo.InvariantCulture);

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
