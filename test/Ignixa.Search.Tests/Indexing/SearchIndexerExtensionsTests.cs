// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.Search.Indexing;
using Ignixa.Search.InMemory;
using Ignixa.Serialization;
using Microsoft.Extensions.Logging.Abstractions;
using static Ignixa.Search.Tests.InMemory.SearchCorpus;

namespace Ignixa.Search.Tests.Indexing;

public class SearchIndexerExtensionsTests
{
    private static readonly IElement Patient =
        JsonSourceNodeFactory.Parse("""{"resourceType":"Patient","id":"p1","gender":"female"}""").ToElement(Schema);

    [Fact]
    public void GivenAnUnknownFailureMode_WhenExtracting_ThenItCannotSilentlySelectLenientIndexing()
    {
        Should.Throw<ArgumentOutOfRangeException>(() =>
            Indexer.Extract(Patient, new SearchExtractionOptions { FailureMode = (SearchIndexingFailureMode)42 }));
    }

    [Fact]
    public void GivenAnIndexerWithoutFailureModes_WhenStrictExtractionIsRequested_ThenItThrowsRatherThanContaining()
    {
        Should.Throw<NotSupportedException>(() => new PlainIndexer().Extract(Patient, SearchExtractionOptions.Strict));
    }

    [Fact]
    public void GivenAnIndexerWithoutFailureModes_WhenDefaultExtractionIsRequested_ThenItExtractsAsBefore()
    {
        var indexer = new PlainIndexer();

        indexer.Extract(Patient, SearchExtractionOptions.Default).ShouldBeEmpty();

        indexer.Calls.ShouldBe(1);
    }

    [Fact]
    public void GivenAPolicyIndexer_WhenExtractedThroughISearchIndexer_ThenItReceivesTheOptions()
    {
        var indexer = new RecordingPolicyIndexer();

        ((ISearchIndexer)indexer).Extract(Patient, SearchExtractionOptions.Strict);

        indexer.Options.ShouldHaveSingleItem().ShouldBe(SearchExtractionOptions.Strict);
    }

    public static TheoryData<string> Decorators => ["lastUpdated", "canonicalReference"];

    [Theory]
    [MemberData(nameof(Decorators))]
    public void GivenADecorator_WhenExtractedWithOptions_ThenItPassesThemToTheInnerIndexer(string decorator)
    {
        var inner = new RecordingPolicyIndexer();

        Decorate(decorator, inner).Extract(Patient, SearchExtractionOptions.Strict);

        inner.Options.ShouldHaveSingleItem().ShouldBe(SearchExtractionOptions.Strict);
    }

    [Theory]
    [MemberData(nameof(Decorators))]
    public void GivenADecorator_WhenExtractedWithoutOptions_ThenTheInnerIndexerGetsTheDefault(string decorator)
    {
        var inner = new RecordingPolicyIndexer();

        Decorate(decorator, inner).Extract(Patient);

        inner.Options.ShouldHaveSingleItem().ShouldBe(SearchExtractionOptions.Default);
    }

    [Theory]
    [MemberData(nameof(Decorators))]
    public void GivenADecoratorOverAnIndexerWithoutFailureModes_WhenStrictExtractionIsRequested_ThenItThrowsRatherThanContaining(string decorator)
    {
        Should.Throw<NotSupportedException>(() => Decorate(decorator, new PlainIndexer()).Extract(Patient, SearchExtractionOptions.Strict));
    }

    private static IPolicySearchIndexer Decorate(string decorator, ISearchIndexer inner) => decorator switch
    {
        "lastUpdated" => new LastUpdatedSearchIndexer(inner, Definitions, NullLogger.Instance),
        "canonicalReference" => new CanonicalReferenceSearchIndexer(inner, Definitions),
        _ => throw new ArgumentOutOfRangeException(nameof(decorator), decorator, null),
    };

    private sealed class PlainIndexer : ISearchIndexer
    {
        public int Calls { get; private set; }

        public IReadOnlyCollection<SearchIndexEntry> Extract(IElement resource)
        {
            Calls++;
            return [];
        }
    }

    private sealed class RecordingPolicyIndexer : IPolicySearchIndexer
    {
        public List<SearchExtractionOptions> Options { get; } = [];

        public IReadOnlyCollection<SearchIndexEntry> Extract(IElement resource) => Extract(resource, SearchExtractionOptions.Default);

        public IReadOnlyCollection<SearchIndexEntry> Extract(IElement resource, SearchExtractionOptions options)
        {
            Options.Add(options);
            return [];
        }
    }
}
