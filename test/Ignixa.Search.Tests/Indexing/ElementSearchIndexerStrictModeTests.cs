// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

using Ignixa.Abstractions;
using Ignixa.FhirPath.Evaluation;
using Ignixa.Search.Definition;
using Ignixa.Search.Indexing;
using Ignixa.Search.Indexing.Converters;
using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Generated;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ignixa.Search.Tests.Indexing;

public class ElementSearchIndexerStrictModeTests
{
    private const string CustomSingleGivenUrl = "http://example.org/fhir/SearchParameter/patient-single-given";
    private const string CustomSingleGivenCode = "single-given";
    private const string CustomSingleGivenExpression = "Patient.name.given.single()";

    private readonly IFhirSchemaProvider _schemaProvider = new R4CoreSchemaProvider();

    [Fact]
    public void GivenDefaultModeAndCustomSingleExpression_WhenPatientHasTwoGivenNames_ThenLogsAndContinuesWithoutThrowing()
    {
        // Arrange
        var definitionManager = CreateDefinitionManager();
        RegisterCustomStringParameter(definitionManager, CustomSingleGivenUrl, CustomSingleGivenCode, "Patient", CustomSingleGivenExpression);

        var capturedLogs = new List<(LogLevel Level, string Message)>();
        using var loggerFactory = new CapturingLoggerFactory(capturedLogs);
        ISearchIndexer indexer = SearchIndexerFactory.CreateInstance(
            _schemaProvider,
            loggerFactory,
            definitionManager,
            NullFhirBaseUriProvider.Instance);

        IElement patient = PatientWithGivenNames("Alice", "Marie").ToElement(_schemaProvider);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = Should.NotThrow(() => indexer.Extract(patient));

        // Assert
        entries.Select(e => e.SearchParameter.Code).ShouldContain("gender");
        entries.Select(e => e.SearchParameter.Code).ShouldNotContain(CustomSingleGivenCode);
        capturedLogs.ShouldContain(l => l.Level == LogLevel.Warning && l.Message.Contains(CustomSingleGivenUrl, StringComparison.Ordinal));
    }

    [Fact]
    public void GivenStrictModeAndCustomSingleExpression_WhenPatientHasTwoGivenNames_ThenThrowsSearchParameterEvaluationException()
    {
        // Arrange
        var definitionManager = CreateDefinitionManager();
        RegisterCustomStringParameter(definitionManager, CustomSingleGivenUrl, CustomSingleGivenCode, "Patient", CustomSingleGivenExpression);

        ISearchIndexer indexer = SearchIndexerFactory.CreateInstance(
            _schemaProvider,
            NullLoggerFactory.Instance,
            definitionManager,
            NullFhirBaseUriProvider.Instance,
            SearchIndexerOptions.Strict);

        IElement patient = PatientWithGivenNames("Alice", "Marie").ToElement(_schemaProvider);

        // Act
        SearchParameterEvaluationException ex = Should.Throw<SearchParameterEvaluationException>(() => indexer.Extract(patient));

        // Assert
        ex.StatusCode.ShouldBe(500);
        ex.SearchParameterCode.ShouldBe(CustomSingleGivenCode);
        ex.SearchParameterUrl.ShouldBe(new Uri(CustomSingleGivenUrl));
        ex.ResourceType.ShouldBe("Patient");
        ex.Expression.ShouldBe(CustomSingleGivenExpression);
        ex.ComponentSearchParameterUrl.ShouldBeNull();
        ex.InnerException.ShouldBeOfType<FhirPathEvaluationException>();
        ex.Issues.ShouldHaveSingleItem();
        ex.Message.ShouldNotContain("Alice");
        ex.Message.ShouldNotContain("Marie");
        ex.Message.ShouldNotContain(CustomSingleGivenExpression);
        ex.Issues.Single().Diagnostics.ShouldNotBeNull().ShouldNotContain(CustomSingleGivenExpression);
    }

    [Fact]
    public void GivenStrictModeAndCustomSingleExpression_WhenOptionalElementIsAbsent_ThenSucceedsWithoutThrowing()
    {
        // Arrange
        var definitionManager = CreateDefinitionManager();
        RegisterCustomStringParameter(definitionManager, CustomSingleGivenUrl, CustomSingleGivenCode, "Patient", CustomSingleGivenExpression);

        ISearchIndexer indexer = SearchIndexerFactory.CreateInstance(
            _schemaProvider,
            NullLoggerFactory.Instance,
            definitionManager,
            NullFhirBaseUriProvider.Instance,
            SearchIndexerOptions.Strict);

        IElement patient = ResourceJsonNode.Parse("""
            {"resourceType":"Patient","id":"p1","gender":"male"}
            """).ToElement(_schemaProvider);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = Should.NotThrow(() => indexer.Extract(patient));

        // Assert
        entries.Select(e => e.SearchParameter.Code).ShouldContain("gender");
        entries.Select(e => e.SearchParameter.Code).ShouldNotContain(CustomSingleGivenCode);
    }

    [Fact]
    public void GivenStrictModeAndCustomSingleExpression_WhenPatientHasSingleGivenName_ThenIndexesCustomParameter()
    {
        // Arrange
        var definitionManager = CreateDefinitionManager();
        RegisterCustomStringParameter(definitionManager, CustomSingleGivenUrl, CustomSingleGivenCode, "Patient", CustomSingleGivenExpression);

        ISearchIndexer indexer = SearchIndexerFactory.CreateInstance(
            _schemaProvider,
            NullLoggerFactory.Instance,
            definitionManager,
            NullFhirBaseUriProvider.Instance,
            SearchIndexerOptions.Strict);

        IElement patient = PatientWithGivenNames("Alice").ToElement(_schemaProvider);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = Should.NotThrow(() => indexer.Extract(patient));

        // Assert
        entries.Select(e => e.SearchParameter.Code).ShouldContain(CustomSingleGivenCode);
    }

    [Fact]
    public void GivenStrictMode_WhenConverterThrowsFormatExceptionOnMalformedTimingEvent_ThenThrowsSearchParameterEvaluationException()
    {
        // Arrange
        var definitionManager = CreateDefinitionManager();
        ISearchIndexer indexer = SearchIndexerFactory.CreateInstance(
            _schemaProvider,
            NullLoggerFactory.Instance,
            definitionManager,
            NullFhirBaseUriProvider.Instance,
            SearchIndexerOptions.Strict);

        IElement serviceRequest = ResourceJsonNode.Parse("""
            {
              "resourceType": "ServiceRequest",
              "id": "sr1",
              "status": "active",
              "intent": "order",
              "subject": { "reference": "Patient/p1" },
              "occurrenceTiming": { "event": ["not-a-date"] }
            }
            """).ToElement(_schemaProvider);

        // Act
        SearchParameterEvaluationException ex = Should.Throw<SearchParameterEvaluationException>(() => indexer.Extract(serviceRequest));

        // Assert
        ex.SearchParameterCode.ShouldBe("occurrence");
        ex.ResourceType.ShouldBe("ServiceRequest");
        ex.ComponentSearchParameterUrl.ShouldBeNull();
        ex.InnerException.ShouldBeOfType<FormatException>();
        ex.Message.ShouldNotContain("not-a-date");
    }

    [Fact]
    public void GivenStrictMode_WhenConverterThrowsUnexpectedException_ThenThrowsSearchParameterEvaluationException()
    {
        // Arrange
        var definitionManager = CreateDefinitionManager();
        var expectedInner = new NullReferenceException("simulated converter bug");
        var indexer = new ElementSearchIndexer(
            new SupportedSearchParameterDefinitionManager(definitionManager),
            new AlwaysThrowingConverterManager(expectedInner),
            new NullReferenceToElementResolver(),
            NullLogger<ElementSearchIndexer>.Instance,
            SearchIndexerOptions.Strict);

        IElement patient = ResourceJsonNode.Parse("""
            {"resourceType":"Patient","id":"p1","gender":"male"}
            """).ToElement(_schemaProvider);

        // Act
        SearchParameterEvaluationException ex = Should.Throw<SearchParameterEvaluationException>(() => indexer.Extract(patient));

        // Assert
        ex.ResourceType.ShouldBe("Patient");
        ex.InnerException.ShouldBeSameAs(expectedInner);
    }

    [Fact]
    public void GivenStrictMode_WhenCompositeRootExpressionFails_ThenThrowsSearchParameterEvaluationException()
    {
        // Arrange
        const string compositeUrl = "http://example.org/fhir/SearchParameter/obs-single-component";
        const string compositeCode = "obs-single-component";
        const string rootExpression = "Observation.component.single()";

        var definitionManager = CreateDefinitionManager();
        RegisterCustomCompositeParameter(
            definitionManager,
            compositeUrl,
            compositeCode,
            "Observation",
            rootExpression,
            ("http://hl7.org/fhir/SearchParameter/Observation-component-code", "code"),
            ("http://hl7.org/fhir/SearchParameter/Observation-component-value-quantity", "value.as(Quantity)"));

        ISearchIndexer indexer = SearchIndexerFactory.CreateInstance(
            _schemaProvider,
            NullLoggerFactory.Instance,
            definitionManager,
            NullFhirBaseUriProvider.Instance,
            SearchIndexerOptions.Strict);

        IElement observation = ObservationWithTwoComponents().ToElement(_schemaProvider);

        // Act
        SearchParameterEvaluationException ex = Should.Throw<SearchParameterEvaluationException>(() => indexer.Extract(observation));

        // Assert
        ex.SearchParameterCode.ShouldBe(compositeCode);
        ex.SearchParameterUrl.ShouldBe(new Uri(compositeUrl));
        ex.ResourceType.ShouldBe("Observation");
        ex.Expression.ShouldBe(rootExpression);
        ex.ComponentSearchParameterUrl.ShouldBeNull();
        ex.InnerException.ShouldBeOfType<FhirPathEvaluationException>();
    }

    [Fact]
    public void GivenStrictMode_WhenCompositeComponentExpressionFails_ThenThrowsSearchParameterEvaluationExceptionWithComponentUrl()
    {
        // Arrange
        const string compositeUrl = "http://example.org/fhir/SearchParameter/obs-component-single-coding";
        const string compositeCode = "obs-component-single-coding";
        const string componentDefinitionUrl = "http://hl7.org/fhir/SearchParameter/Observation-component-code";
        const string failingComponentExpression = "code.coding.single()";

        var definitionManager = CreateDefinitionManager();
        RegisterCustomCompositeParameter(
            definitionManager,
            compositeUrl,
            compositeCode,
            "Observation",
            "Observation.component",
            (componentDefinitionUrl, failingComponentExpression),
            ("http://hl7.org/fhir/SearchParameter/Observation-component-value-quantity", "value.as(Quantity)"));

        ISearchIndexer indexer = SearchIndexerFactory.CreateInstance(
            _schemaProvider,
            NullLoggerFactory.Instance,
            definitionManager,
            NullFhirBaseUriProvider.Instance,
            SearchIndexerOptions.Strict);

        IElement observation = ResourceJsonNode.Parse("""
            {
              "resourceType": "Observation",
              "id": "obs1",
              "status": "final",
              "code": { "coding": [{ "system": "http://loinc.org", "code": "85354-9" }] },
              "component": [
                {
                  "code": {
                    "coding": [
                      { "system": "http://loinc.org", "code": "8480-6" },
                      { "system": "http://snomed.info/sct", "code": "271649006" }
                    ]
                  },
                  "valueQuantity": { "value": 120, "unit": "mmHg" }
                }
              ]
            }
            """).ToElement(_schemaProvider);

        // Act
        SearchParameterEvaluationException ex = Should.Throw<SearchParameterEvaluationException>(() => indexer.Extract(observation));

        // Assert
        ex.SearchParameterCode.ShouldBe(compositeCode);
        ex.SearchParameterUrl.ShouldBe(new Uri(compositeUrl));
        ex.ResourceType.ShouldBe("Observation");
        ex.Expression.ShouldBe(failingComponentExpression);
        ex.ComponentSearchParameterUrl.ShouldBe(new Uri(componentDefinitionUrl));
        ex.InnerException.ShouldBeOfType<FhirPathEvaluationException>();
    }

    [Fact]
    public void GivenStrictMode_WhenCompositeComponentConverterFails_ThenThrowsSearchParameterEvaluationExceptionWithComponentUrl()
    {
        // Arrange
        const string compositeUrl = "http://example.org/fhir/SearchParameter/obs-component-converter-fail";
        const string compositeCode = "obs-component-converter-fail";
        const string componentDefinitionUrl = "http://hl7.org/fhir/SearchParameter/Observation-component-code";

        var definitionManager = CreateDefinitionManager();
        RegisterCustomCompositeParameter(
            definitionManager,
            compositeUrl,
            compositeCode,
            "Observation",
            "Observation.component",
            (componentDefinitionUrl, "code"),
            ("http://hl7.org/fhir/SearchParameter/Observation-component-value-quantity", "value.as(Quantity)"));

        var expectedInner = new FormatException("simulated component converter failure");

        IElement observation = ResourceJsonNode.Parse("""
            {
              "resourceType": "Observation",
              "id": "obs1",
              "status": "final",
              "code": { "coding": [{ "system": "http://loinc.org", "code": "85354-9" }] },
              "component": [
                {
                  "code": { "coding": [{ "system": "http://loinc.org", "code": "8480-6" }] },
                  "valueQuantity": { "value": 120, "unit": "mmHg" }
                }
              ]
            }
            """).ToElement(_schemaProvider);

        // Act - restrict to only the custom composite parameter via a scoped manager so earlier non-composite parameters do not throw first
        var compositeOnlyManager = new SingleParameterDefinitionManager(
            definitionManager.TryGetSearchParameter(new Uri(compositeUrl), out var compositeInfo)
                ? compositeInfo
                : throw new InvalidOperationException("Composite parameter was not registered."));

        var compositeIndexer = new ElementSearchIndexer(
            compositeOnlyManager,
            new AlwaysThrowingConverterManager(expectedInner),
            new NullReferenceToElementResolver(),
            NullLogger<ElementSearchIndexer>.Instance,
            SearchIndexerOptions.Strict);

        SearchParameterEvaluationException ex = Should.Throw<SearchParameterEvaluationException>(() => compositeIndexer.Extract(observation));

        // Assert
        ex.SearchParameterCode.ShouldBe(compositeCode);
        ex.SearchParameterUrl.ShouldBe(new Uri(compositeUrl));
        ex.ResourceType.ShouldBe("Observation");
        ex.Expression.ShouldBe("code");
        ex.ComponentSearchParameterUrl.ShouldBe(new Uri(componentDefinitionUrl));
        ex.InnerException.ShouldBeSameAs(expectedInner);
    }

    [Fact]
    public void GivenStrictMode_WhenReferenceSearchParameterWithResolveFails_ThenThrowsSearchParameterEvaluationException()
    {
        // Arrange
        const string refParamUrl = "http://example.org/fhir/SearchParameter/patient-single-gp-practitioner";
        const string refParamCode = "single-gp-practitioner";
        const string refExpression = "Patient.generalPractitioner.where(resolve() is Practitioner).single()";

        var definitionManager = CreateDefinitionManager();
        RegisterCustomParameter(definitionManager, refParamUrl, refParamCode, "Patient", "reference", refExpression);

        ISearchIndexer indexer = SearchIndexerFactory.CreateInstance(
            _schemaProvider,
            NullLoggerFactory.Instance,
            definitionManager,
            NullFhirBaseUriProvider.Instance,
            SearchIndexerOptions.Strict);

        IElement patient = ResourceJsonNode.Parse("""
            {
              "resourceType": "Patient",
              "id": "p1",
              "generalPractitioner": [
                { "reference": "Practitioner/pr1" },
                { "reference": "Practitioner/pr2" }
              ]
            }
            """).ToElement(_schemaProvider);

        // Act
        SearchParameterEvaluationException ex = Should.Throw<SearchParameterEvaluationException>(() => indexer.Extract(patient));

        // Assert
        ex.SearchParameterCode.ShouldBe(refParamCode);
        ex.SearchParameterUrl.ShouldBe(new Uri(refParamUrl));
        ex.ResourceType.ShouldBe("Patient");
        ex.Expression.ShouldBe(refExpression);
        ex.InnerException.ShouldBeOfType<FhirPathEvaluationException>();
    }

    [Fact]
    public void GivenStrictMode_WhenConverterThrowsOperationCanceledException_ThenPropagatesOperationCanceledExceptionUnwrapped()
    {
        // Arrange
        var definitionManager = CreateDefinitionManager();
        var expectedCancellation = new OperationCanceledException("cancelled");
        var indexer = new ElementSearchIndexer(
            new SupportedSearchParameterDefinitionManager(definitionManager),
            new AlwaysThrowingConverterManager(expectedCancellation),
            new NullReferenceToElementResolver(),
            NullLogger<ElementSearchIndexer>.Instance,
            SearchIndexerOptions.Strict);

        IElement patient = ResourceJsonNode.Parse("""
            {"resourceType":"Patient","id":"p1","gender":"male"}
            """).ToElement(_schemaProvider);

        // Act & Assert
        OperationCanceledException ex = Should.Throw<OperationCanceledException>(() => indexer.Extract(patient));
        ex.ShouldBeSameAs(expectedCancellation);
    }

    [Fact]
    public void GivenStrictMode_WhenConverterThrowsAggregateExceptionWithCancellation_ThenPropagatesAggregateExceptionUnwrapped()
    {
        // Arrange
        var definitionManager = CreateDefinitionManager();
        var expectedAggregate = new AggregateException(new OperationCanceledException("cancelled"));
        var indexer = new ElementSearchIndexer(
            new SupportedSearchParameterDefinitionManager(definitionManager),
            new AlwaysThrowingConverterManager(expectedAggregate),
            new NullReferenceToElementResolver(),
            NullLogger<ElementSearchIndexer>.Instance,
            SearchIndexerOptions.Strict);

        IElement patient = ResourceJsonNode.Parse("""
            {"resourceType":"Patient","id":"p1","gender":"male"}
            """).ToElement(_schemaProvider);

        // Act & Assert
        AggregateException ex = Should.Throw<AggregateException>(() => indexer.Extract(patient));
        ex.ShouldBeSameAs(expectedAggregate);
    }

    [Fact]
    public void GivenNullOptions_WhenCreatingIndexer_ThenThrowsArgumentNullException()
    {
        // Arrange
        var definitionManager = CreateDefinitionManager();
        var (converterManager, elementResolver) = SearchIndexerFactory.CreateIndexingComponents(_schemaProvider, NullFhirBaseUriProvider.Instance);

        // Act & Assert
        Should.Throw<ArgumentNullException>(() => SearchIndexerFactory.CreateInstance(
            _schemaProvider,
            NullLoggerFactory.Instance,
            definitionManager,
            NullFhirBaseUriProvider.Instance,
            null!));

        Should.Throw<ArgumentNullException>(() => new ElementSearchIndexer(
            new SupportedSearchParameterDefinitionManager(definitionManager),
            converterManager,
            elementResolver,
            NullLogger<ElementSearchIndexer>.Instance,
            null!));
    }

    [Fact]
    public void GivenInvalidFailureBehavior_WhenConstructingSearchIndexerOptions_ThenThrowsArgumentOutOfRangeException()
    {
        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() => new SearchIndexerOptions
        {
            FailureBehavior = (SearchIndexingFailureBehavior)999,
        });
    }

    private SearchParameterDefinitionManager CreateDefinitionManager()
    {
        return new SearchParameterDefinitionManager(
            _schemaProvider,
            NullLogger<SearchParameterDefinitionManager>.Instance);
    }

    private void RegisterCustomStringParameter(
        SearchParameterDefinitionManager definitionManager,
        string url,
        string code,
        string resourceType,
        string expression)
    {
        RegisterCustomParameter(definitionManager, url, code, resourceType, "string", expression);
    }

    private void RegisterCustomParameter(
        SearchParameterDefinitionManager definitionManager,
        string url,
        string code,
        string resourceType,
        string type,
        string expression)
    {
        IElement sp = ResourceJsonNode.Parse($$"""
            {
              "resourceType": "SearchParameter",
              "id": "{{code}}",
              "url": "{{url}}",
              "name": "{{code}}",
              "status": "active",
              "code": "{{code}}",
              "base": ["{{resourceType}}"],
              "type": "{{type}}",
              "expression": {{System.Text.Json.JsonSerializer.Serialize(expression)}}
            }
            """).ToElement(_schemaProvider);

        definitionManager.AddNewSearchParameters([sp]);
        definitionManager.TryGetSearchParameter(new Uri(url), out var info).ShouldBeTrue();
        info.IsSupported = true;
        info.IsSearchable = true;
    }

    private void RegisterCustomCompositeParameter(
        SearchParameterDefinitionManager definitionManager,
        string url,
        string code,
        string resourceType,
        string rootExpression,
        params (string DefinitionUrl, string Expression)[] components)
    {
        string componentsJson = string.Join(",", components.Select(c =>
            $$"""{"definition":{{System.Text.Json.JsonSerializer.Serialize(c.DefinitionUrl)}},"expression":{{System.Text.Json.JsonSerializer.Serialize(c.Expression)}}}"""));

        IElement sp = ResourceJsonNode.Parse($$"""
            {
              "resourceType": "SearchParameter",
              "id": "{{code}}",
              "url": "{{url}}",
              "name": "{{code}}",
              "status": "active",
              "code": "{{code}}",
              "base": ["{{resourceType}}"],
              "type": "composite",
              "expression": {{System.Text.Json.JsonSerializer.Serialize(rootExpression)}},
              "component": [{{componentsJson}}]
            }
            """).ToElement(_schemaProvider);

        definitionManager.AddNewSearchParameters([sp]);
        definitionManager.TryGetSearchParameter(new Uri(url), out var info).ShouldBeTrue();
        info.IsSupported = true;
        info.IsSearchable = true;
    }

    private static ResourceJsonNode PatientWithGivenNames(params string[] givenNames)
    {
        string givenJson = string.Join(",", givenNames.Select(g => System.Text.Json.JsonSerializer.Serialize(g)));
        return ResourceJsonNode.Parse($$"""
            {
              "resourceType": "Patient",
              "id": "p1",
              "gender": "female",
              "name": [{ "family": "Smith", "given": [{{givenJson}}] }]
            }
            """);
    }

    private static ResourceJsonNode ObservationWithTwoComponents() => ResourceJsonNode.Parse("""
        {
          "resourceType": "Observation",
          "id": "obs1",
          "status": "final",
          "code": { "coding": [{ "system": "http://loinc.org", "code": "85354-9" }] },
          "component": [
            {
              "code": { "coding": [{ "system": "http://loinc.org", "code": "8480-6" }] },
              "valueQuantity": { "value": 120, "unit": "mmHg" }
            },
            {
              "code": { "coding": [{ "system": "http://loinc.org", "code": "8462-4" }] },
              "valueQuantity": { "value": 80, "unit": "mmHg" }
            }
          ]
        }
        """);

    private sealed class NullReferenceToElementResolver : IReferenceToElementResolver
    {
        public IElement Resolve(string reference) => null!;
    }

    private sealed class AlwaysThrowingConverterManager(Exception toThrow) : IElementToSearchValueConverterManager
    {
        public bool TryGetConverter(string fhirType, Type searchValueType, out IElementToSearchValueConverter converter)
        {
            converter = new ThrowingConverter(toThrow);
            return true;
        }
    }

    private sealed class ThrowingConverter(Exception toThrow) : IElementToSearchValueConverter
    {
        public IReadOnlyList<string> FhirTypes { get; } = ["code"];

        public Type SearchValueType => typeof(TokenSearchValue);

        public IEnumerable<ISearchValue> ConvertTo(IElement value) => throw toThrow;
    }

    private sealed class SingleParameterDefinitionManager(Ignixa.Search.Models.SearchParameterInfo parameter) : ISupportedSearchParameterDefinitionManager
    {
        public IEnumerable<Ignixa.Search.Models.SearchParameterInfo> AllSearchParameters => [parameter];

        public IReadOnlyDictionary<string, string> SearchParameterHashMap => new Dictionary<string, string>();

        public IEnumerable<Ignixa.Search.Models.SearchParameterInfo> GetSearchParameters(string resourceType) => [parameter];

        public bool TryGetSearchParameters(string resourceType, out IEnumerable<Ignixa.Search.Models.SearchParameterInfo> searchParameters)
        {
            searchParameters = [parameter];
            return true;
        }

        public IEnumerable<Ignixa.Search.Models.SearchParameterInfo> GetSearchParametersRequiringReindexing() => [];

        public bool TryGetSearchParameter(string resourceType, string code, out Ignixa.Search.Models.SearchParameterInfo value)
        {
            value = parameter;
            return true;
        }

        public Ignixa.Search.Models.SearchParameterInfo GetSearchParameter(string resourceType, string code) => parameter;

        public bool TryGetSearchParameter(Uri definitionUri, out Ignixa.Search.Models.SearchParameterInfo value)
        {
            value = parameter;
            return true;
        }

        public Ignixa.Search.Models.SearchParameterInfo GetSearchParameter(Uri definitionUri) => parameter;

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

    private sealed class CapturingLoggerFactory(List<(LogLevel Level, string Message)> captured) : ILoggerFactory
    {
        public void AddProvider(ILoggerProvider provider)
        {
        }

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(captured);

        public void Dispose()
        {
        }
    }

    private sealed class CapturingLogger(List<(LogLevel Level, string Message)> captured) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            captured.Add((logLevel, formatter(state, exception)));
        }
    }
}
