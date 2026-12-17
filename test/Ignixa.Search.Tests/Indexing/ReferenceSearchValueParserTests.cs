// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.Search.Definition;
using Ignixa.Search.Indexing;
using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace Ignixa.Search.Tests.Indexing;

public class ReferenceSearchValueParserTests
{
    private static readonly IFhirSchemaProvider R4Schema = FhirVersion.R4.GetSchemaProvider();

    private static IFhirSchemaProvider CreateSchemaProvider() => R4Schema;

    [Fact]
    public void GivenDefaultLimit_WhenParsing64CharId_ThenReturnsFullId()
    {
        // Arrange
        var parser = new ReferenceSearchValueParser(CreateSchemaProvider(), NullFhirBaseUriProvider.Instance);
        string id64 = new('a', 64);

        // Act
        ReferenceSearchValue result = parser.Parse($"Patient/{id64}");

        // Assert
        result.ResourceType.ShouldBe("Patient");
        result.ResourceId.ShouldBe(id64);
    }

    [Fact]
    public void GivenDefaultLimit_WhenParsing65CharId_ThenLimitsTo64Chars()
    {
        // Arrange
        var parser = new ReferenceSearchValueParser(CreateSchemaProvider(), NullFhirBaseUriProvider.Instance);
        string id65 = new('a', 65);

        // Act
        ReferenceSearchValue result = parser.Parse($"Patient/{id65}");

        // Assert
        result.ResourceType.ShouldBe("Patient");
        result.ResourceId.Length.ShouldBe(ReferenceSearchValueParser.DefaultMaxResourceIdLength);
        result.ResourceId.ShouldBe(id65[..64]);
    }

    [Fact]
    public void GivenCustomLimit128_WhenParsing80CharRelativeReference_ThenReturnsFull80CharId()
    {
        // Arrange
        var parser = new ReferenceSearchValueParser(CreateSchemaProvider(), NullFhirBaseUriProvider.Instance, maxResourceIdLength: 128);
        string id80 = new('b', 80);

        // Act
        ReferenceSearchValue result = parser.Parse($"Patient/{id80}");

        // Assert
        result.ResourceType.ShouldBe("Patient");
        result.ResourceId.ShouldBe(id80);
    }

    [Fact]
    public void GivenCustomLimit128_WhenParsing80CharAbsoluteReference_ThenReturnsFull80CharIdAndBaseUri()
    {
        // Arrange
        var parser = new ReferenceSearchValueParser(CreateSchemaProvider(), NullFhirBaseUriProvider.Instance, maxResourceIdLength: 128);
        string id80 = new('c', 80);

        // Act
        ReferenceSearchValue result = parser.Parse($"https://example.org/fhir/Patient/{id80}");

        // Assert
        result.Kind.ShouldBe(ReferenceKind.External);
        result.BaseUri.ShouldBe(new Uri("https://example.org/fhir/"));
        result.ResourceType.ShouldBe("Patient");
        result.ResourceId.ShouldBe(id80);
    }

    [Fact]
    public void GivenCustomLimit128_WhenParsing80CharVersionedReference_ThenReturnsFull80CharId()
    {
        // Arrange
        var parser = new ReferenceSearchValueParser(CreateSchemaProvider(), NullFhirBaseUriProvider.Instance, maxResourceIdLength: 128);
        string id80 = new('d', 80);
        string version80 = new('1', 80);

        // Act
        ReferenceSearchValue result = parser.Parse($"Patient/{id80}/_history/{version80}");

        // Assert
        result.ResourceType.ShouldBe("Patient");
        result.ResourceId.ShouldBe(id80);
    }

    [Fact]
    public void GivenCustomLimit128_WhenParsing129CharId_ThenLimitsTo128Chars()
    {
        // Arrange
        var parser = new ReferenceSearchValueParser(CreateSchemaProvider(), NullFhirBaseUriProvider.Instance, maxResourceIdLength: 128);
        string id129 = new('e', 129);

        // Act
        ReferenceSearchValue result = parser.Parse($"Patient/{id129}");

        // Assert
        result.ResourceType.ShouldBe("Patient");
        result.ResourceId.Length.ShouldBe(128);
        result.ResourceId.ShouldBe(id129[..128]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-64)]
    [InlineData(ReferenceSearchValueParser.MaxAllowedResourceIdLength + 1)]
    public void GivenInvalidMaxResourceIdLength_WhenConstructingParser_ThenThrowsArgumentOutOfRangeException(int invalidLimit)
    {
        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() =>
            new ReferenceSearchValueParser(CreateSchemaProvider(), NullFhirBaseUriProvider.Instance, invalidLimit));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(ReferenceSearchValueParser.MaxAllowedResourceIdLength + 1)]
    public void GivenInvalidMaxResourceIdLength_WhenCreatingSearchIndexer_ThenThrowsArgumentOutOfRangeException(int invalidLimit)
    {
        // Arrange
        IFhirSchemaProvider schema = FhirVersion.R4.GetSchemaProvider();
        var definitions = new SearchParameterDefinitionManager(schema, NullLogger<SearchParameterDefinitionManager>.Instance);

        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() =>
            SearchIndexerFactory.CreateInstance(schema, NullLoggerFactory.Instance, definitions, NullFhirBaseUriProvider.Instance, invalidLimit));
    }

    [Fact]
    public void GivenCustomLimit128_WhenIndexingObservationWith80CharPatientReference_ThenExtractsFull80CharResourceId()
    {
        // Arrange
        IFhirSchemaProvider schema = FhirVersion.R4.GetSchemaProvider();
        var definitions = new SearchParameterDefinitionManager(schema, NullLogger<SearchParameterDefinitionManager>.Instance);
        ISearchIndexer indexer = SearchIndexerFactory.CreateInstance(
            schema,
            NullLoggerFactory.Instance,
            definitions,
            NullFhirBaseUriProvider.Instance,
            maxResourceIdLength: 128);

        string id80 = new('p', 80);
        var json = JsonNode.Parse($$"""
            {
              "resourceType": "Observation",
              "id": "obs-1",
              "status": "final",
              "code": { "text": "test" },
              "subject": { "reference": "Patient/{{id80}}" }
            }
            """)!;
        IElement element = JsonNodeSourceNode.Create(json).ToElement(schema);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(element);

        // Assert
        ReferenceSearchValue subjectRef = entries
            .Where(e => e.SearchParameter.Code == "subject")
            .Select(e => e.Value)
            .OfType<ReferenceSearchValue>()
            .ShouldHaveSingleItem();

        subjectRef.ResourceType.ShouldBe("Patient");
        subjectRef.ResourceId.ShouldBe(id80);
    }

    [Fact]
    public void GivenDefaultLimit_WhenIndexingObservationWith80CharPatientReference_ThenTruncatesTo64Chars()
    {
        // Arrange
        IFhirSchemaProvider schema = FhirVersion.R4.GetSchemaProvider();
        var definitions = new SearchParameterDefinitionManager(schema, NullLogger<SearchParameterDefinitionManager>.Instance);
        ISearchIndexer indexer = SearchIndexerFactory.CreateInstance(
            schema,
            NullLoggerFactory.Instance,
            definitions,
            NullFhirBaseUriProvider.Instance);

        string id80 = new('p', 80);
        var json = JsonNode.Parse($$"""
            {
              "resourceType": "Observation",
              "id": "obs-1",
              "status": "final",
              "code": { "text": "test" },
              "subject": { "reference": "Patient/{{id80}}" }
            }
            """)!;
        IElement element = JsonNodeSourceNode.Create(json).ToElement(schema);

        // Act
        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(element);

        // Assert
        ReferenceSearchValue subjectRef = entries
            .Where(e => e.SearchParameter.Code == "subject")
            .Select(e => e.Value)
            .OfType<ReferenceSearchValue>()
            .ShouldHaveSingleItem();

        subjectRef.ResourceType.ShouldBe("Patient");
        subjectRef.ResourceId.ShouldBe(id80[..64]);
    }
}
