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

public class ElementSearchIndexerRollbackTests
{
    private static readonly Uri GoodParamUrl = new("http://example.org/fhir/SearchParameter/good");
    private static readonly Uri FailingParamUrl = new("http://example.org/fhir/SearchParameter/failing");
    private static readonly Uri CompositeParamUrl = new("http://example.org/fhir/SearchParameter/failing-composite");
    private static readonly Uri ComponentCodeUrl = new("http://example.org/fhir/SearchParameter/component-code");
    private static readonly Uri ComponentValueUrl = new("http://example.org/fhir/SearchParameter/component-value");

    [Fact]
    public void GivenALazyConverterThatYieldsOneValueThenThrows_WhenExtractedWithDefaultOptions_ThenPartialEntryIsRolledBackAndEarlierParametersRemain()
    {
        var goodParam = new SearchParameterInfo("good", "good", SearchParamType.Token, GoodParamUrl, expression: "Patient.gender");
        var failingParam = new SearchParameterInfo("failing", "failing", SearchParamType.String, FailingParamUrl, expression: "Patient.name.family");

        var indexer = CreateIndexer(
            [goodParam, failingParam],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("code", typeof(TokenSearchValue))] = new ConstantConverter("code", typeof(TokenSearchValue), e => [new TokenSearchValue(null, e.Value?.ToString() ?? string.Empty, null)]),
                [("string", typeof(StringSearchValue))] = new YieldThenThrowConverter("string", typeof(StringSearchValue), new FormatException("bad value")),
            }));

        IElement patient = JsonSourceNodeFactory.Parse("""{"resourceType":"Patient","id":"p1","gender":"female","name":[{"family":"Smith"}]}""").ToElement(Schema);

        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(patient, SearchExtractionOptions.Default);

        entries.Select(e => e.SearchParameter.Code).ShouldBe(["good"]);
    }

    [Fact]
    public void GivenALazyConverterThatYieldsOneValueThenThrows_WhenExtractedWithStrictOptions_ThenSearchIndexingExceptionIsThrown()
    {
        var goodParam = new SearchParameterInfo("good", "good", SearchParamType.Token, GoodParamUrl, expression: "Patient.gender");
        var failingParam = new SearchParameterInfo("failing", "failing", SearchParamType.String, FailingParamUrl, expression: "Patient.name.family");

        var indexer = CreateIndexer(
            [goodParam, failingParam],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("code", typeof(TokenSearchValue))] = new ConstantConverter("code", typeof(TokenSearchValue), e => [new TokenSearchValue(null, e.Value?.ToString() ?? string.Empty, null)]),
                [("string", typeof(StringSearchValue))] = new YieldThenThrowConverter("string", typeof(StringSearchValue), new FormatException("bad value")),
            }));

        IElement patient = JsonSourceNodeFactory.Parse("""{"resourceType":"Patient","id":"p1","gender":"female","name":[{"family":"Smith"}]}""").ToElement(Schema);

        SearchIndexingException ex = Should.Throw<SearchIndexingException>(() => indexer.Extract(patient, SearchExtractionOptions.Strict));

        ex.SearchParameterUrl.ShouldBe(FailingParamUrl.ToString());
        ex.ResourceType.ShouldBe("Patient");
        ex.Stage.ShouldBe("Conversion");
        ex.InnerException.ShouldBeOfType<FormatException>();
    }

    [Fact]
    public void GivenALazyConverterThatYieldsOneValueThenThrowsOnSecondElement_WhenExtractedWithDefaultOptions_ThenFirstElementsEntriesSurviveWhileSecondElementsPartialEntryRollsBack()
    {
        var failingParam = new SearchParameterInfo("failing", "failing", SearchParamType.String, FailingParamUrl, expression: "Patient.name.family");

        var indexer = CreateIndexer(
            [failingParam],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("string", typeof(StringSearchValue))] = new SelectiveYieldThenThrowConverter("string", typeof(StringSearchValue), failingInput: "Bad", new FormatException("bad value")),
            }));

        IElement patient = JsonSourceNodeFactory.Parse("""{"resourceType":"Patient","id":"p1","name":[{"family":"Good"},{"family":"Bad"}]}""").ToElement(Schema);

        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(patient, SearchExtractionOptions.Default);

        entries.Select(e => ((StringSearchValue)e.Value).String).ShouldBe(["Good"]);
    }

    [Fact]
    public void GivenALazyExpressionThatYieldsOneElementThenThrows_WhenExtractedWithDefaultOptions_ThenPartialEntryIsRolledBackAndEarlierParametersRemain()
    {
        var goodParam = new SearchParameterInfo("good", "good", SearchParamType.Token, GoodParamUrl, expression: "Observation.status");
        // The first coding satisfies the guard and yields before the second coding trips `system + 1`.
        var failingParam = new SearchParameterInfo(
            "failing",
            "failing",
            SearchParamType.String,
            FailingParamUrl,
            expression: "Observation.code.coding.where(code = 'ok' or (system + 1 = 'boom')).code");

        var indexer = CreateIndexer(
            [goodParam, failingParam],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("code", typeof(TokenSearchValue))] = new ConstantConverter("code", typeof(TokenSearchValue), e => [new TokenSearchValue(null, e.Value?.ToString() ?? string.Empty, null)]),
                [("code", typeof(StringSearchValue))] = new ConstantConverter("code", typeof(StringSearchValue), e => [new StringSearchValue(e.Value?.ToString() ?? string.Empty)]),
            }));

        IElement observation = JsonSourceNodeFactory.Parse("""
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
            """).ToElement(Schema);

        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(observation, SearchExtractionOptions.Default);

        entries.Select(e => e.SearchParameter.Code).ShouldBe(["good"]);
    }

    [Fact]
    public void GivenALazyExpressionThatYieldsOneElementThenThrows_WhenExtractedWithStrictOptions_ThenSearchIndexingExceptionIsThrown()
    {
        var failingParam = new SearchParameterInfo(
            "failing",
            "failing",
            SearchParamType.String,
            FailingParamUrl,
            expression: "Observation.code.coding.where(code = 'ok' or (system + 1 = 'boom')).code");

        var indexer = CreateIndexer(
            [failingParam],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("code", typeof(StringSearchValue))] = new ConstantConverter("code", typeof(StringSearchValue), e => [new StringSearchValue(e.Value?.ToString() ?? string.Empty)]),
            }));

        IElement observation = JsonSourceNodeFactory.Parse("""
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
            """).ToElement(Schema);

        SearchIndexingException ex = Should.Throw<SearchIndexingException>(() => indexer.Extract(observation, SearchExtractionOptions.Strict));

        ex.SearchParameterUrl.ShouldBe(FailingParamUrl.ToString());
        ex.ResourceType.ShouldBe("Observation");
        ex.Stage.ShouldBe("Evaluation");
    }

    [Fact]
    public void GivenACompositeWithALazyRootExpressionThatYieldsOneElementThenThrows_WhenExtractedWithDefaultOptions_ThenPartialCompositeEntryIsRolledBackAndEarlierParametersRemain()
    {
        var goodParam = new SearchParameterInfo("good", "good", SearchParamType.Token, GoodParamUrl, expression: "Observation.status");
        var codeDef = new SearchParameterInfo("code", "code", SearchParamType.Token, ComponentCodeUrl, expression: "code");
        var valueDef = new SearchParameterInfo("val", "val", SearchParamType.String, ComponentValueUrl, expression: "system");
        var composite = new SearchParameterInfo(
            "failing-composite",
            "failing-composite",
            SearchParamType.Composite,
            CompositeParamUrl,
            components:
            [
                new SearchParameterComponentInfo(ComponentCodeUrl, "code") { ResolvedSearchParameter = codeDef },
                new SearchParameterComponentInfo(ComponentValueUrl, "system") { ResolvedSearchParameter = valueDef },
            ],
            expression: "Observation.code.coding.where(code = 'ok' or (system + 1 = 'boom'))");

        var indexer = CreateIndexer(
            [goodParam, composite],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("code", typeof(TokenSearchValue))] = new ConstantConverter("code", typeof(TokenSearchValue), e => [new TokenSearchValue(null, e.Value?.ToString() ?? string.Empty, null)]),
                [("uri", typeof(StringSearchValue))] = new ConstantConverter("uri", typeof(StringSearchValue), e => [new StringSearchValue(e.Value?.ToString() ?? string.Empty)]),
            }));

        IElement observation = JsonSourceNodeFactory.Parse("""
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
            """).ToElement(Schema);

        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(observation, SearchExtractionOptions.Default);

        entries.Select(e => e.SearchParameter.Code).ShouldBe(["good"]);
        SearchIndexingException strictEx = Should.Throw<SearchIndexingException>(() => indexer.Extract(observation, SearchExtractionOptions.Strict));
        strictEx.SearchParameterUrl.ShouldBe(CompositeParamUrl.ToString());
        strictEx.Stage.ShouldBe("Evaluation");
    }

    [Fact]
    public void GivenACompositeWithALazyComponentConverterThatYieldsOneValueThenThrows_WhenExtracted_ThenPartialValueRollsBackInDefaultModeAndStrictThrows()
    {
        var codeDef = new SearchParameterInfo("code", "code", SearchParamType.Token, ComponentCodeUrl, expression: "code");
        var valueDef = new SearchParameterInfo("val", "val", SearchParamType.String, ComponentValueUrl, expression: "system");
        var composite = new SearchParameterInfo(
            "failing-composite",
            "failing-composite",
            SearchParamType.Composite,
            CompositeParamUrl,
            components:
            [
                new SearchParameterComponentInfo(ComponentCodeUrl, "code") { ResolvedSearchParameter = codeDef },
                new SearchParameterComponentInfo(ComponentValueUrl, "system") { ResolvedSearchParameter = valueDef },
            ],
            expression: "Observation.code.coding");

        var indexer = CreateIndexer(
            [composite],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("code", typeof(TokenSearchValue))] = new ConstantConverter("code", typeof(TokenSearchValue), e => [new TokenSearchValue(null, e.Value?.ToString() ?? string.Empty, null)]),
                [("uri", typeof(StringSearchValue))] = new YieldThenThrowConverter("uri", typeof(StringSearchValue), new FormatException("bad component")),
            }));

        IElement observation = JsonSourceNodeFactory.Parse("""
            {
              "resourceType": "Observation",
              "id": "o1",
              "status": "final",
              "code": {
                "coding": [
                  { "system": "http://loinc.org", "code": "ok" }
                ]
              }
            }
            """).ToElement(Schema);

        indexer.Extract(observation, SearchExtractionOptions.Default).ShouldBeEmpty();

        SearchIndexingException strictEx = Should.Throw<SearchIndexingException>(() => indexer.Extract(observation, SearchExtractionOptions.Strict));
        strictEx.SearchParameterUrl.ShouldBe(ComponentValueUrl.ToString());
        strictEx.Stage.ShouldBe("Conversion");
        strictEx.InnerException.ShouldBeOfType<FormatException>();
    }

    [Theory]
    [InlineData(SearchIndexingFailureMode.LogAndContinue)]
    [InlineData(SearchIndexingFailureMode.ThrowOnFailure)]
    public void GivenAConverterThatThrowsOperationCanceledException_WhenExtracted_ThenCancellationPropagatesUnwrapped(SearchIndexingFailureMode mode)
    {
        var param = new SearchParameterInfo("failing", "failing", SearchParamType.String, FailingParamUrl, expression: "Patient.name.family");
        var indexer = CreateIndexer(
            [param],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("string", typeof(StringSearchValue))] = new YieldThenThrowConverter("string", typeof(StringSearchValue), new OperationCanceledException("cancelled")),
            }));

        IElement patient = JsonSourceNodeFactory.Parse("""{"resourceType":"Patient","id":"p1","name":[{"family":"Smith"}]}""").ToElement(Schema);

        Should.Throw<OperationCanceledException>(() => indexer.Extract(patient, new SearchExtractionOptions { FailureMode = mode }));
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
            yield return new StringSearchValue("partial-must-be-rolled-back");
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
                yield return new StringSearchValue("partial-must-be-rolled-back");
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
