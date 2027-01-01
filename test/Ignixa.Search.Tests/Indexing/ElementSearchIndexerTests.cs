// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;
using Ignixa.Abstractions;
using Ignixa.FhirPath.Evaluation;
using Ignixa.Search.Definition;
using Ignixa.Search.Indexing;
using Ignixa.Search.Indexing.Converters;
using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Search.Models;
using Ignixa.Serialization;
using Ignixa.Specification.ValueSets.Normative;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using static Ignixa.Search.Tests.InMemory.SearchCorpus;

namespace Ignixa.Search.Tests.Indexing;

public class ElementSearchIndexerTests
{
    private static readonly Uri GoodParamUrl = new("http://example.org/fhir/SearchParameter/good");
    private static readonly Uri AfterParamUrl = new("http://example.org/fhir/SearchParameter/after");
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
        var afterParam = new SearchParameterInfo("after", "after", SearchParamType.Token, AfterParamUrl, expression: "Observation.status");
        var indexer = CreateIndexer(
            [goodParam, failingParam, afterParam],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("code", typeof(TokenSearchValue))] = new ConstantConverter("code", typeof(TokenSearchValue), e => [new TokenSearchValue(null, e.Value?.ToString() ?? string.Empty, null)]),
                [("code", typeof(StringSearchValue))] = new ConstantConverter("code", typeof(StringSearchValue), e => [new StringSearchValue(e.Value?.ToString() ?? string.Empty)]),
            }));
        IElement observation = JsonSourceNodeFactory.Parse(ObservationWithTwoCodings).ToElement(Schema);
        ShouldYieldOnceThenThrow(observation, YieldThenFailCodings + ".code");

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(observation, SearchExtractionOptions.Default);

        // Assert
        entries.Select(e => e.SearchParameter.Code).ShouldBe(["good", "after"]);
    }

    [Fact]
    public void GivenACompositeRootExpressionThatYieldsThenThrows_WhenExtracted_ThenTheCompositeIndexesNothingAndSiblingsStillIndex()
    {
        // Arrange
        var goodParam = new SearchParameterInfo("good", "good", SearchParamType.Token, GoodParamUrl, expression: "Observation.status");
        var afterParam = new SearchParameterInfo("after", "after", SearchParamType.Token, AfterParamUrl, expression: "Observation.status");
        var indexer = CreateIndexer(
            [goodParam, CodingComposite(YieldThenFailCodings), afterParam],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("code", typeof(TokenSearchValue))] = new ConstantConverter("code", typeof(TokenSearchValue), e => [new TokenSearchValue(null, e.Value?.ToString() ?? string.Empty, null)]),
                [("uri", typeof(StringSearchValue))] = new ConstantConverter("uri", typeof(StringSearchValue), e => [new StringSearchValue(e.Value?.ToString() ?? string.Empty)]),
            }));
        IElement observation = JsonSourceNodeFactory.Parse(ObservationWithTwoCodings).ToElement(Schema);
        ShouldYieldOnceThenThrow(observation, YieldThenFailCodings);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(observation, SearchExtractionOptions.Default);

        // Assert
        entries.Select(e => e.SearchParameter.Code).ShouldBe(["good", "after"]);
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

    [Theory]
    [InlineData("%rootResource.id", "o1")]
    [InlineData("%resource.id", "o1")]
    [InlineData("resolve().id", "p1")]
    [InlineData("getResourceKey()", "Observation/o1")]
    public void GivenACompositeComponentReadingTheRootResource_WhenExtracted_ThenItSeesTheIndexedResource(string componentExpression, string expected)
    {
        // Arrange
        var referenceDef = new SearchParameterInfo("reference", "reference", SearchParamType.Token, ComponentCodeUrl, expression: "reference");
        var ownerDef = new SearchParameterInfo("owner", "owner", SearchParamType.Token, ComponentValueUrl, expression: componentExpression);
        var composite = new SearchParameterInfo(
            "performer-owner",
            "performer-owner",
            SearchParamType.Composite,
            CompositeParamUrl,
            components:
            [
                new SearchParameterComponentInfo(ComponentCodeUrl, "reference") { ResolvedSearchParameter = referenceDef },
                new SearchParameterComponentInfo(ComponentValueUrl, componentExpression) { ResolvedSearchParameter = ownerDef },
            ],
            expression: "Observation.performer");
        var tokenConverter = new ConstantConverter("string", typeof(TokenSearchValue), e => [new TokenSearchValue(null, e.Value?.ToString() ?? string.Empty, null)]);
        var indexer = CreateIndexer(
            [composite],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("id", typeof(TokenSearchValue))] = tokenConverter,
                [("string", typeof(TokenSearchValue))] = tokenConverter,
            }));
        IElement observation = JsonSourceNodeFactory.Parse("""
            {
              "resourceType": "Observation",
              "id": "o1",
              "contained": [{ "resourceType": "Patient", "id": "p1" }],
              "status": "final",
              "code": { "text": "hr" },
              "performer": [{ "reference": "#p1" }]
            }
            """).ToElement(Schema);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(observation, SearchExtractionOptions.Default);

        // Assert
        var composites = entries.Select(e => (CompositeIndexSearchValue)e.Value).ToList();
        composites.Count.ShouldBe(1);
        composites[0].Components[1].Cast<TokenSearchValue>().Select(t => t.Code).ShouldBe([expected]);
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

    [Theory]
    [InlineData(new[] { "Patient" }, "Patient")]
    [InlineData(new[] { "Patient", "Group" }, null)]
    public void GivenACompositeReferenceComponentWithoutAType_WhenExtracted_ThenItTakesTheTypeOnlyWhenTheComponentAllowsOneTarget(string[] targets, string? expectedType)
    {
        // Arrange
        var codeDef = new SearchParameterInfo("code", "code", SearchParamType.Token, ComponentCodeUrl, expression: "code.text");
        var subjectDef = new SearchParameterInfo("subject", "subject", SearchParamType.Reference, ComponentValueUrl, expression: "subject", targetResourceTypes: targets);
        var composite = new SearchParameterInfo(
            "code-subject",
            "code-subject",
            SearchParamType.Composite,
            CompositeParamUrl,
            components:
            [
                new SearchParameterComponentInfo(ComponentCodeUrl, "code.text") { ResolvedSearchParameter = codeDef },
                new SearchParameterComponentInfo(ComponentValueUrl, "subject") { ResolvedSearchParameter = subjectDef },
            ],
            expression: "Observation");
        var indexer = CreateIndexer(
            [composite],
            new MapConverterManager(new Dictionary<(string, Type), IElementToSearchValueConverter>
            {
                [("string", typeof(TokenSearchValue))] = new ConstantConverter("string", typeof(TokenSearchValue), e => [new TokenSearchValue(null, e.Value?.ToString() ?? string.Empty, null)]),
                [("Reference", typeof(ReferenceSearchValue))] = new ConstantConverter("Reference", typeof(ReferenceSearchValue), _ => [new ReferenceSearchValue(ReferenceKind.Internal, null, null, "p1")]),
            }));
        IElement observation = JsonSourceNodeFactory.Parse("""
            {"resourceType":"Observation","id":"o1","status":"final","code":{"text":"x"},"subject":{"reference":"p1"}}
            """).ToElement(Schema);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(observation, SearchExtractionOptions.Default);

        // Assert
        var reference = (ReferenceSearchValue)((CompositeIndexSearchValue)entries.Single().Value).Components[1].Single();
        reference.ResourceType.ShouldBe(expectedType);
        reference.ResourceId.ShouldBe("p1");
    }

    private static void ShouldYieldOnceThenThrow(IElement resource, string expression)
    {
        using IEnumerator<IElement> results = resource.Select(expression).GetEnumerator();
        results.MoveNext().ShouldBeTrue();
        Should.Throw<FhirPathEvaluationException>(() => results.MoveNext());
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
        IElementToSearchValueConverterManager converterManager)
    {
        var definitions = Substitute.For<ISupportedSearchParameterDefinitionManager>();
        definitions.GetSearchParameters(Arg.Any<string>()).Returns(parameters);
        return new(definitions, converterManager, Substitute.For<IReferenceToElementResolver>(), NullLogger<ElementSearchIndexer>.Instance);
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
}
