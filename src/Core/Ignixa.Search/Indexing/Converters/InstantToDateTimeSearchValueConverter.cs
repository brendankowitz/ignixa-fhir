// -------------------------------------------------------------------------------------------------
// Copyright (c) Microsoft Corporation.All rights reserved.
// Licensed under the MIT License (MIT).See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Abstractions;
using Ignixa.Search.Models;

namespace Ignixa.Search.Indexing.Converters;

/// <summary>
/// A converter used to convert from <see cref="Instant"/> to a list of <see cref="DateTimeSearchValue"/>.
/// </summary>
public class InstantToDateTimeSearchValueConverter : FhirElementToSearchValueConverter<DateTimeSearchValue>
{
    public InstantToDateTimeSearchValueConverter()
        : base("instant")
    {
    }

    protected override IEnumerable<ISearchValue> Convert(IElement value)
    {
        string stringValue = value?.Value?.ToString();

        if (string.IsNullOrWhiteSpace(stringValue))
            yield break;

        // Parsed like every other date value, so sub-tick digits truncate and an unreadable literal throws, but an
        // instant still indexes as a point rather than a range (https://hl7.org/fhir/R4/search.html#date).
        DateTimeOffset instant = PartialDateTime.Parse(stringValue).ToDateTimeOffset(
            defaultMonth: 1,
            defaultDaySelector: (_, _) => 1,
            defaultHour: 0,
            defaultMinute: 0,
            defaultSecond: 0,
            defaultFraction: 0m,
            defaultUtcOffset: TimeSpan.Zero);

        yield return new DateTimeSearchValue(instant);
    }
}
