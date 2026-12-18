// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Search.Indexing;
using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Search.Models;
using Ignixa.Specification.ValueSets.Normative;

namespace Ignixa.Search.Tests.Indexing;

public class ElementSearchIndexerMinMaxTests
{
    private static readonly Uri NameParamUrl = new("http://hl7.org/fhir/SearchParameter/Patient-name");
    private static readonly Uri DateParamUrl = new("http://hl7.org/fhir/SearchParameter/clinical-date");
    private static readonly Uri CodeParamUrl = new("http://hl7.org/fhir/SearchParameter/clinical-code");
    private static readonly Uri CompositeParamUrl = new("http://hl7.org/fhir/SearchParameter/Observation-code-value-quantity");

    [Fact]
    public void GivenZeroSortableEntries_WhenMarkingMinMax_ThenCompletesWithoutMarkingAnything()
    {
        var tokenParam = new SearchParameterInfo("code", "code", SearchParamType.Token, CodeParamUrl);
        var entries = new List<SearchIndexEntry>
        {
            new(tokenParam, new TokenSearchValue("http://loinc.org", "1234-5", null)),
        };

        ElementSearchIndexer.MarkMinMaxValues([]);
        ElementSearchIndexer.MarkMinMaxValues(entries);

        entries.Count.ShouldBe(1);
    }

    [Fact]
    public void GivenDisabledSortParameter_WhenMarkingMinMax_ThenIsMinAndIsMaxStayFalse()
    {
        var disabledParam = new SearchParameterInfo("name", "name", SearchParamType.String, NameParamUrl)
        {
            SortStatus = SortParameterStatus.Disabled,
        };
        var first = new StringSearchValue("Alpha");
        var second = new StringSearchValue("Zeta");
        var entries = new List<SearchIndexEntry>
        {
            new(disabledParam, first),
            new(disabledParam, second),
        };

        ElementSearchIndexer.MarkMinMaxValues(entries);

        first.IsMin.ShouldBeFalse();
        first.IsMax.ShouldBeFalse();
        second.IsMin.ShouldBeFalse();
        second.IsMax.ShouldBeFalse();
    }

    [Fact]
    public void GivenSingleSortableEntry_WhenMarkingMinMax_ThenSoleValueIsMarkedBothMinAndMax()
    {
        var nameParam = new SearchParameterInfo("name", "name", SearchParamType.String, NameParamUrl);
        var sole = new StringSearchValue("Only");
        var entries = new List<SearchIndexEntry> { new(nameParam, sole) };

        ElementSearchIndexer.MarkMinMaxValues(entries);

        sole.IsMin.ShouldBeTrue();
        sole.IsMax.ShouldBeTrue();
    }

    [Fact]
    public void GivenTiedSortableEntries_WhenMarkingMinMax_ThenFirstWinnerPreservesMinAndMax()
    {
        var nameParam = new SearchParameterInfo("name", "name", SearchParamType.String, NameParamUrl);
        var firstMin = new StringSearchValue("Alpha");
        var tiedMin = new StringSearchValue("alpha");
        var firstMax = new StringSearchValue("Zeta");
        var tiedMax = new StringSearchValue("ZETA");

        var entries = new List<SearchIndexEntry>
        {
            new(nameParam, firstMin),
            new(nameParam, tiedMin),
            new(nameParam, firstMax),
            new(nameParam, tiedMax),
        };

        ElementSearchIndexer.MarkMinMaxValues(entries);

        firstMin.IsMin.ShouldBeTrue();
        firstMin.IsMax.ShouldBeFalse();
        tiedMin.IsMin.ShouldBeFalse();
        tiedMin.IsMax.ShouldBeFalse();
        firstMax.IsMin.ShouldBeFalse();
        firstMax.IsMax.ShouldBeTrue();
        tiedMax.IsMin.ShouldBeFalse();
        tiedMax.IsMax.ShouldBeFalse();
    }

    [Fact]
    public void GivenDateTimeRangeEntriesWithDistinctMinAndMaxBounds_WhenMarkingMinMax_ThenMinAndMaxAreMarkedIndependently()
    {
        var dateParam = new SearchParameterInfo("date", "date", SearchParamType.Date, DateParamUrl);
        var earliestStart = new DateTimeSearchValue(PartialDateTime.Parse("2020-01-01"), PartialDateTime.Parse("2021-06-01"));
        var middle = new DateTimeSearchValue(PartialDateTime.Parse("2021-01-01"), PartialDateTime.Parse("2022-01-01"));
        var latestEnd = new DateTimeSearchValue(PartialDateTime.Parse("2020-06-01"), PartialDateTime.Parse("2025-12-31"));

        var entries = new List<SearchIndexEntry>
        {
            new(dateParam, middle),
            new(dateParam, latestEnd),
            new(dateParam, earliestStart),
        };

        ElementSearchIndexer.MarkMinMaxValues(entries);

        earliestStart.IsMin.ShouldBeTrue();
        earliestStart.IsMax.ShouldBeFalse();
        middle.IsMin.ShouldBeFalse();
        middle.IsMax.ShouldBeFalse();
        latestEnd.IsMin.ShouldBeFalse();
        latestEnd.IsMax.ShouldBeTrue();
    }

    [Fact]
    public void GivenMixedSortableCompositeAndNonSortableEntries_WhenMarkingMinMax_ThenOnlyEnabledSortableParametersAreMarkedPerUrl()
    {
        var nameParam = new SearchParameterInfo("name", "name", SearchParamType.String, NameParamUrl);
        var dateParam = new SearchParameterInfo("date", "date", SearchParamType.Date, DateParamUrl);
        var codeParam = new SearchParameterInfo("code", "code", SearchParamType.Token, CodeParamUrl);
        var compositeParam = new SearchParameterInfo("code-value-quantity", "code-value-quantity", SearchParamType.Composite, CompositeParamUrl);

        var nameLow = new StringSearchValue("Adams");
        var nameHigh = new StringSearchValue("Zorro");
        var dateLow = new DateTimeSearchValue(PartialDateTime.Parse("2020-01-01"));
        var dateHigh = new DateTimeSearchValue(PartialDateTime.Parse("2024-01-01"));
        var compositeValue = new CompositeIndexSearchValue([[new TokenSearchValue("http://loinc.org", "1", null)]]);

        // Pass as a non-List IReadOnlyCollection to cover the fallback enumeration path too.
        IReadOnlyCollection<SearchIndexEntry> entries =
        [
            new(codeParam, new TokenSearchValue("http://loinc.org", "1", null)),
            new(compositeParam, compositeValue),
            new(nameParam, nameHigh),
            new(dateParam, dateHigh),
            new(nameParam, nameLow),
            new(dateParam, dateLow),
        ];

        ElementSearchIndexer.MarkMinMaxValues(entries);

        nameLow.IsMin.ShouldBeTrue();
        nameLow.IsMax.ShouldBeFalse();
        nameHigh.IsMin.ShouldBeFalse();
        nameHigh.IsMax.ShouldBeTrue();
        dateLow.IsMin.ShouldBeTrue();
        dateLow.IsMax.ShouldBeFalse();
        dateHigh.IsMin.ShouldBeFalse();
        dateHigh.IsMax.ShouldBeTrue();
    }
}
