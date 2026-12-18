// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;
using Ignixa.Abstractions;
using Ignixa.Search.Definition;
using Ignixa.Search.Indexing;
using Ignixa.Search.Indexing.Converters;
using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Search.Models;
using Ignixa.Serialization;
using Ignixa.Specification.ValueSets.Normative;
using Microsoft.Extensions.Logging.Abstractions;
using static Ignixa.Search.Tests.InMemory.SearchCorpus;

namespace Ignixa.Search.Tests.Indexing;

public class ElementSearchIndexerTests
{
    private static readonly Uri GoodParamUrl = new("http://example.org/fhir/SearchParameter/good");
    private static readonly Uri FailingParamUrl = new("http://example.org/fhir/SearchParameter/failing");
    private static readonly Uri CompositeParamUrl = new("http://example.org/fhir/SearchParameter/failing-composite");
    private static readonly Uri ComponentCodeUrl = new("http://example.org/fhir/SearchParameter/component-code");
    private static readonly Uri ComponentValueUrl = new("http://example.org/fhir/SearchParameter/component-value");

    // The first coding passes the where() and is yielded before the second trips `system + 1`.
    private const string YieldThenFailCodings = "Observation.code.coding.where(code = 'ok' or (system + 1 = 'boom'))";

    private const string ObservationWithTwoCodings = """
        {
          "resourceType": "Observation",
          "id": "o1",
          "status": "final",
          "code": {
            "coding": [
              { "system": "http://loinc.org", "code": "ok" },
              { "system": "http://loinc.org", "code": "trip" }
            ]
          }
        }
        """;

    // The indexer appends straight into the resource's entry list, so the next four pin that a value yielded before a
    // failure never reaches it: evaluation and conversion are materialized first, and a failure contributes nothing.
    [Fact]
    public void GivenAConverterThatYieldsThenThrowsForOneElement_WhenExtracted_ThenOnlyTheOtherElementsValuesAreIndexed()
    {
        // Arrange
        var failingParam = new SearchParameterInfo("failing", "failing", SearchParamType.String, FailingParamUrl, expression: "Patient.name.family");
        var indexer = CreateIndexer(
            [failingParam],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("string", typeof(StringSearchValue))] = new SelectiveYieldThenThrowConverter("string", typeof(StringSearchValue), failingInput: "Bad", new FormatException("bad value")),
            }));
        IElement patient = JsonSourceNodeFactory.Parse("""{"resourceType":"Patient","id":"p1","name":[{"family":"Good"},{"family":"Bad"},{"family":"Last"}]}""").ToElement(Schema);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(patient, SearchExtractionOptions.Default);

        // Assert
        entries.Select(e => ((StringSearchValue)e.Value).String).ShouldBe(["Good", "Last"]);
    }

    [Fact]
    public void GivenAnExpressionThatYieldsThenThrows_WhenExtracted_ThenTheParameterIndexesNothingAndSiblingsStillIndex()
    {
        // Arrange
        var goodParam = new SearchParameterInfo("good", "good", SearchParamType.Token, GoodParamUrl, expression: "Observation.status");
        var failingParam = new SearchParameterInfo("failing", "failing", SearchParamType.String, FailingParamUrl, expression: YieldThenFailCodings + ".code");
        var indexer = CreateIndexer(
            [goodParam, failingParam],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("code", typeof(TokenSearchValue))] = new ConstantConverter("code", typeof(TokenSearchValue), e => [new TokenSearchValue(null, e.Value?.ToString() ?? string.Empty, null)]),
                [("code", typeof(StringSearchValue))] = new ConstantConverter("code", typeof(StringSearchValue), e => [new StringSearchValue(e.Value?.ToString() ?? string.Empty)]),
            }));
        IElement observation = JsonSourceNodeFactory.Parse(ObservationWithTwoCodings).ToElement(Schema);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(observation, SearchExtractionOptions.Default);

        // Assert
        entries.Select(e => e.SearchParameter.Code).ShouldBe(["good"]);
    }

    [Fact]
    public void GivenACompositeRootExpressionThatYieldsThenThrows_WhenExtracted_ThenTheCompositeIndexesNothingAndSiblingsStillIndex()
    {
        // Arrange
        var goodParam = new SearchParameterInfo("good", "good", SearchParamType.Token, GoodParamUrl, expression: "Observation.status");
        var indexer = CreateIndexer(
            [goodParam, CodingComposite(YieldThenFailCodings)],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("code", typeof(TokenSearchValue))] = new ConstantConverter("code", typeof(TokenSearchValue), e => [new TokenSearchValue(null, e.Value?.ToString() ?? string.Empty, null)]),
                [("uri", typeof(StringSearchValue))] = new ConstantConverter("uri", typeof(StringSearchValue), e => [new StringSearchValue(e.Value?.ToString() ?? string.Empty)]),
            }));
        IElement observation = JsonSourceNodeFactory.Parse(ObservationWithTwoCodings).ToElement(Schema);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(observation, SearchExtractionOptions.Default);

        // Assert
        entries.Select(e => e.SearchParameter.Code).ShouldBe(["good"]);
    }

    [Fact]
    public void GivenACompositeComponentConverterThatYieldsThenThrows_WhenExtracted_ThenNoCompositeIsIndexedAndStrictNamesTheComposite()
    {
        // Arrange
        var indexer = CreateIndexer(
            [CodingComposite("Observation.code.coding")],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("code", typeof(TokenSearchValue))] = new ConstantConverter("code", typeof(TokenSearchValue), e => [new TokenSearchValue(null, e.Value?.ToString() ?? string.Empty, null)]),
                [("uri", typeof(StringSearchValue))] = new YieldThenThrowConverter("uri", typeof(StringSearchValue), new FormatException("bad component")),
            }));
        IElement observation = JsonSourceNodeFactory.Parse("""
            {"resourceType":"Observation","id":"o1","status":"final","code":{"coding":[{"system":"http://loinc.org","code":"ok"}]}}
            """).ToElement(Schema);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(observation, SearchExtractionOptions.Default);
        SearchIndexingException strictFailure = Should.Throw<SearchIndexingException>(() => indexer.Extract(observation, SearchExtractionOptions.Strict));

        // Assert
        entries.ShouldBeEmpty();
        strictFailure.SearchParameterUrl.ShouldBe(CompositeParamUrl.ToString());
        strictFailure.Stage.ShouldBe("Conversion");
        strictFailure.InnerException.ShouldBeOfType<FormatException>();
    }

    [Fact]
    public void GivenACompositeComponentReadingRootResource_WhenExtracted_ThenItSeesTheIndexedResource()
    {
        // Arrange
        var codeDef = new SearchParameterInfo("code", "code", SearchParamType.Token, ComponentCodeUrl, expression: "code");
        var ownerDef = new SearchParameterInfo("owner", "owner", SearchParamType.Token, ComponentValueUrl, expression: "%rootResource.id");
        var composite = new SearchParameterInfo(
            "coding-owner",
            "coding-owner",
            SearchParamType.Composite,
            CompositeParamUrl,
            components:
            [
                new SearchParameterComponentInfo(ComponentCodeUrl, "code") { ResolvedSearchParameter = codeDef },
                new SearchParameterComponentInfo(ComponentValueUrl, "%rootResource.id") { ResolvedSearchParameter = ownerDef },
            ],
            expression: "Observation.code.coding");
        var tokenConverter = new ConstantConverter("code", typeof(TokenSearchValue), e => [new TokenSearchValue(null, e.Value?.ToString() ?? string.Empty, null)]);
        var indexer = CreateIndexer(
            [composite],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("code", typeof(TokenSearchValue))] = tokenConverter,
                [("id", typeof(TokenSearchValue))] = tokenConverter,
                [("string", typeof(TokenSearchValue))] = tokenConverter,
            }));
        IElement observation = JsonSourceNodeFactory.Parse("""
            {"resourceType":"Observation","id":"o1","status":"final","code":{"coding":[{"system":"http://loinc.org","code":"ok"}]}}
            """).ToElement(Schema);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(observation, SearchExtractionOptions.Default);

        // Assert
        var composites = entries.Select(e => (CompositeIndexSearchValue)e.Value).ToList();
        composites.Count.ShouldBe(1);
        composites[0].Components[1].Cast<TokenSearchValue>().Select(t => t.Code).ShouldBe(["o1"]);
    }

    [Fact]
    public void GivenACompositeComponentWithAValueNotValidAsAComponent_WhenExtracted_ThenOnlyTheValidValueIsKept()
    {
        // Arrange
        var notAComponent = new CompositeIndexSearchValue([[new TokenSearchValue(null, "nested", null)]]);
        var indexer = CreateIndexer(
            [CodingComposite("Observation.code.coding")],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("code", typeof(TokenSearchValue))] = new ConstantConverter("code", typeof(TokenSearchValue), e => [new TokenSearchValue(null, e.Value?.ToString() ?? string.Empty, null), notAComponent]),
                [("uri", typeof(StringSearchValue))] = new ConstantConverter("uri", typeof(StringSearchValue), e => [new StringSearchValue(e.Value?.ToString() ?? string.Empty)]),
            }));
        IElement observation = JsonSourceNodeFactory.Parse("""
            {"resourceType":"Observation","id":"o1","status":"final","code":{"coding":[{"system":"http://loinc.org","code":"ok"}]}}
            """).ToElement(Schema);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(observation, SearchExtractionOptions.Default);

        // Assert
        var composite = (CompositeIndexSearchValue)entries.Single().Value;
        composite.Components[0].Cast<TokenSearchValue>().Select(t => t.Code).ShouldBe(["ok"]);
    }

    [Theory]
    [InlineData(new[] { "Patient" }, "Patient")]
    [InlineData(new[] { "Patient", "Group" }, null)]
    public void GivenAReferenceWithoutAType_WhenExtracted_ThenItTakesTheTypeOnlyWhenTheParameterAllowsOneTarget(string[] targets, string? expectedType)
    {
        // Arrange
        var subject = new SearchParameterInfo("subject", "subject", SearchParamType.Reference, GoodParamUrl, expression: "Observation.subject", targetResourceTypes: targets);
        var indexer = CreateIndexer(
            [subject],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("Reference", typeof(ReferenceSearchValue))] = new ConstantConverter("Reference", typeof(ReferenceSearchValue), _ => [new ReferenceSearchValue(ReferenceKind.Internal, null, null, "p1")]),
            }));
        IElement observation = JsonSourceNodeFactory.Parse("""
            {"resourceType":"Observation","id":"o1","status":"final","code":{"text":"x"},"subject":{"reference":"p1"}}
            """).ToElement(Schema);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(observation, SearchExtractionOptions.Default);

        // Assert
        var reference = (ReferenceSearchValue)entries.Single().Value;
        reference.ResourceType.ShouldBe(expectedType);
        reference.ResourceId.ShouldBe("p1");
    }

    private static SearchParameterInfo CodingComposite(string expression)
    {
        var codeDef = new SearchParameterInfo("code", "code", SearchParamType.Token, ComponentCodeUrl, expression: "code");
        var valueDef = new SearchParameterInfo("val", "val", SearchParamType.String, ComponentValueUrl, expression: "system");

        return new SearchParameterInfo(
            "failing-composite",
            "failing-composite",
            SearchParamType.Composite,
            CompositeParamUrl,
            components:
            [
                new SearchParameterComponentInfo(ComponentCodeUrl, "code") { ResolvedSearchParameter = codeDef },
                new SearchParameterComponentInfo(ComponentValueUrl, "system") { ResolvedSearchParameter = valueDef },
            ],
            expression: expression);
    }

    private static ElementSearchIndexer CreateIndexer(
        IReadOnlyList<SearchParameterInfo> parameters,
        IElementToSearchValueConverterManager converterManager) =>
        new(
            new StaticSearchParameterManager(parameters),
            converterManager,
            new NullReferenceResolver(),
            NullLogger<ElementSearchIndexer>.Instance);

    private sealed class StaticSearchParameterManager(IReadOnlyList<SearchParameterInfo> parameters)
        : ISupportedSearchParameterDefinitionManager
    {
        public IEnumerable<SearchParameterInfo> AllSearchParameters => parameters;

        public IReadOnlyDictionary<string, string> SearchParameterHashMap =>
            new Dictionary<string, string>();

        public IEnumerable<SearchParameterInfo> GetSearchParameters(string resourceType) => parameters;

        public bool TryGetSearchParameters(string resourceType, out IEnumerable<SearchParameterInfo> searchParameters)
        {
            searchParameters = parameters;
            return true;
        }

        public IEnumerable<SearchParameterInfo> GetSearchParametersRequiringReindexing() => [];

        public SearchParameterInfo GetSearchParameter(string resourceType, string name) =>
            parameters.First(p => p.Code == name);

        public bool TryGetSearchParameter(string resourceType, string name, [NotNullWhen(true)] out SearchParameterInfo? value)
        {
            value = parameters.FirstOrDefault(p => p.Code == name);
            return value is not null;
        }

        public bool TryGetSearchParameter(Uri definitionUri, [NotNullWhen(true)] out SearchParameterInfo? value)
        {
            value = parameters.FirstOrDefault(p => p.Url == definitionUri);
            return value is not null;
        }

        public SearchParameterInfo GetSearchParameter(Uri definitionUri) =>
            parameters.First(p => p.Url == definitionUri);

        public void UpdateSearchParameterHashMap(Dictionary<string, string> updatedSearchParamHashMap)
        {
        }

        public string GetSearchParameterHashForResourceType(string resourceType) => string.Empty;

        public void AddNewSearchParameters(IReadOnlyCollection<IElement> searchParameters, bool calculateHash = true)
        {
        }

        public void DeleteSearchParameter(string url, bool calculateHash = true)
        {
        }
    }

    private sealed class MapConverterManager(Dictionary<(string FhirType, Type SearchValueType), IElementToSearchValueConverter> map)
        : IElementToSearchValueConverterManager
    {
        public bool TryGetConverter(string fhirTypeName, Type searchValueType, [NotNullWhen(true)] out IElementToSearchValueConverter? converter) =>
            map.TryGetValue((fhirTypeName, searchValueType), out converter);
    }

    private sealed class ConstantConverter(
        string fhirType,
        Type searchValueType,
        Func<IElement, IEnumerable<ISearchValue>> convert) : IElementToSearchValueConverter
    {
        public IReadOnlyList<string> FhirTypes { get; } = [fhirType];

        public Type SearchValueType => searchValueType;

        public IEnumerable<ISearchValue> ConvertTo(IElement value) => convert(value);
    }

    private sealed class YieldThenThrowConverter(string fhirType, Type searchValueType, Exception failure)
        : IElementToSearchValueConverter
    {
        public IReadOnlyList<string> FhirTypes { get; } = [fhirType];

        public Type SearchValueType => searchValueType;

        public IEnumerable<ISearchValue> ConvertTo(IElement value)
        {
            yield return new StringSearchValue("partial-must-not-be-indexed");
            throw failure;
        }
    }

    private sealed class SelectiveYieldThenThrowConverter(string fhirType, Type searchValueType, string failingInput, Exception failure)
        : IElementToSearchValueConverter
    {
        public IReadOnlyList<string> FhirTypes { get; } = [fhirType];

        public Type SearchValueType => searchValueType;

        public IEnumerable<ISearchValue> ConvertTo(IElement value)
        {
            string text = value.Value?.ToString() ?? string.Empty;
            if (text == failingInput)
            {
                yield return new StringSearchValue("partial-must-not-be-indexed");
                throw failure;
            }

            yield return new StringSearchValue(text);
        }
    }

    private sealed class NullReferenceResolver : IReferenceToElementResolver
    {
        public IElement Resolve(string reference) => null!;
    }
}
