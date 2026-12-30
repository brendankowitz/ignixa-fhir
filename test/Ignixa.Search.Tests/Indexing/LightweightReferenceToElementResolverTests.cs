// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.Search.Definition;
using Ignixa.Search.Indexing;
using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Specification;
using Ignixa.Specification.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ignixa.Search.Tests.Indexing;

public class LightweightReferenceToElementResolverTests
{
    private readonly IFhirSchemaProvider _schemaProvider = FhirVersion.R4.GetSchemaProvider();
    private readonly LightweightReferenceToElementResolver _resolver;

    public LightweightReferenceToElementResolverTests()
    {
        var parser = new ReferenceSearchValueParser(_schemaProvider, NullFhirBaseUriProvider.Instance);
        _resolver = new LightweightReferenceToElementResolver(parser, _schemaProvider);
    }

    [Theory]
    [InlineData("Patient/123", "Patient", "123")]
    [InlineData("https://example.org/fhir/Practitioner/prac-1", "Practitioner", "prac-1")]
    [InlineData("Observation/obs-1/_history/2", "Observation", "obs-1")]
    [InlineData("https://example.org/fhir/Encounter/enc-42/_history/3", "Encounter", "enc-42")]
    public void GivenTypedReference_WhenResolved_ThenReturnsElementWithResourceTypeAndId(
        string reference,
        string expectedResourceType,
        string expectedId)
    {
        IElement? resolved = _resolver.Resolve(reference);

        resolved.ShouldNotBeNull();
        resolved.InstanceType.ShouldBe(expectedResourceType);
        resolved.Children("id").Select(c => c.Value).ShouldBe([expectedId]);
    }

    [Fact]
    public void GivenResolveExistsFilter_WhenIndexingPerformers_ThenOnlyContainedAndTypedReferencesMatch()
    {
        VersionedCorpus r4 = VersionedCorpus.For(FhirVersion.R4);
        var definitions = new SearchParameterDefinitionManager(r4.Schema, NullLogger<SearchParameterDefinitionManager>.Instance);
        definitions.AddNewSearchParameters([r4.Parse("""
            {
              "resourceType": "SearchParameter", "url": "http://example.org/SearchParameter/resolved-performer",
              "name": "ResolvedPerformer", "status": "active", "code": "resolved-performer",
              "base": ["Observation"], "type": "string",
              "expression": "Observation.performer.where(resolve().exists()).display"
            }
            """)]);
        ISearchIndexer indexer = SearchIndexerFactory.CreateInstance(
            r4.Schema, NullLoggerFactory.Instance, definitions, NullFhirBaseUriProvider.Instance);
        IElement observation = r4.Parse("""
            {
              "resourceType": "Observation", "status": "final", "code": {"text": "Pulse"},
              "contained": [{"resourceType": "Practitioner", "id": "local"}],
              "performer": [
                {"reference": "#local", "display": "Contained"},
                {"reference": "#missing", "display": "Missing"},
                {"reference": "urn:uuid:11111111-2222-3333-4444-555555555555", "display": "Unresolved"},
                {"reference": "Practitioner/123", "display": "Typed"}
              ]
            }
            """);

        IReadOnlyCollection<SearchIndexEntry> entries = indexer.Extract(observation);

        entries.Where(entry => entry.SearchParameter.Code == "resolved-performer")
            .Select(entry => entry.Value.ShouldBeOfType<StringSearchValue>().String)
            .ShouldBe(["Contained", "Typed"], ignoreOrder: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GivenNullOrWhitespaceReference_WhenResolved_ThenReturnsNull(string? reference)
    {
        IElement? resolved = _resolver.Resolve(reference!);

        resolved.ShouldBeNull();
    }

    [Theory]
    [InlineData("urn:uuid:11111111-2222-3333-4444-555555555555")]
    [InlineData("#contained-1")]
    [InlineData("unparseable-reference")]
    [InlineData("https://example.org/UnknownType/123")]
    [InlineData("not-a-ref\"with\\quotes{and}braces")]
    public void GivenUntypedReference_WhenResolved_ThenReturnsNullWithoutThrowing(string reference)
    {
        IElement? resolved = Should.NotThrow(() => _resolver.Resolve(reference));

        resolved.ShouldBeNull();
    }

    [Theory]
    [InlineData("id\"with\"quotes")]
    [InlineData("id\\with\\backslashes")]
    [InlineData("id{with}braces\nand\tcontrols")]
    public void GivenParserReturningIdWithJsonSpecialCharacters_WhenResolved_ThenPreservesLiteralId(string specialId)
    {
        var stubParser = new StubReferenceSearchValueParser(
            new ReferenceSearchValue(ReferenceKind.InternalOrExternal, null, "Patient", specialId));
        var resolver = new LightweightReferenceToElementResolver(stubParser, _schemaProvider);

        IElement? resolved = Should.NotThrow(() => resolver.Resolve("ignored"));

        resolved.ShouldNotBeNull();
        resolved.InstanceType.ShouldBe("Patient");
        resolved.Children("id").Select(c => c.Value).ShouldBe([specialId]);
    }

    [Fact]
    public void GivenParserReturningIdWithJsonInjectionPayload_WhenResolved_ThenDoesNotInjectProperties()
    {
        const string injectedId = "123\",\"active\":true,\"x\":\"456";
        var stubParser = new StubReferenceSearchValueParser(
            new ReferenceSearchValue(ReferenceKind.InternalOrExternal, null, "Patient", injectedId));
        var resolver = new LightweightReferenceToElementResolver(stubParser, _schemaProvider);

        IElement? resolved = resolver.Resolve("ignored");

        resolved.ShouldNotBeNull();
        resolved.InstanceType.ShouldBe("Patient");
        resolved.Children("id").Select(c => c.Value).ShouldBe([injectedId]);
        resolved.Children("active").ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GivenParserReturningMissingOrWhitespaceResourceType_WhenResolved_ThenReturnsNull(string? resourceType)
    {
        var stubParser = new StubReferenceSearchValueParser(
            new ReferenceSearchValue(ReferenceKind.InternalOrExternal, null, resourceType!, "123"));
        var resolver = new LightweightReferenceToElementResolver(stubParser, _schemaProvider);

        IElement? resolved = resolver.Resolve("ignored");

        resolved.ShouldBeNull();
    }

    [Fact]
    public void GivenParserReturningNull_WhenResolved_ThenReturnsNull()
    {
        var stubParser = new StubReferenceSearchValueParser(null);
        var resolver = new LightweightReferenceToElementResolver(stubParser, _schemaProvider);

        IElement? resolved = resolver.Resolve("Patient/123");

        resolved.ShouldBeNull();
    }

    private sealed class StubReferenceSearchValueParser(ReferenceSearchValue? result) : IReferenceSearchValueParser
    {
        public ReferenceSearchValue Parse(string s) => result!;
    }
}
