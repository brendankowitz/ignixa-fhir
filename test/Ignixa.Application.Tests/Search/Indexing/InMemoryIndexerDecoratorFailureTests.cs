// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable
#pragma warning disable IGNIXAEXP001 // The in-memory decorators are experimental.

using Ignixa.Abstractions;
using Ignixa.Search.Definition;
using Ignixa.Search.Indexing;
using Ignixa.Search.InMemory;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Generated;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;

namespace Ignixa.Application.Tests.Search.Indexing;

/// <summary>
/// Strict extraction through what the in-memory decorators read themselves (<c>instantiatesCanonical</c> for
/// <see cref="CanonicalReferenceSearchIndexer"/>, <c>meta.lastUpdated</c> for <see cref="LastUpdatedSearchIndexer"/>):
/// an ordinary failure names the decorator's parameter, and a failure that stops the whole operation is never wrapped.
/// </summary>
public class InMemoryIndexerDecoratorFailureTests
{
    private const string CanonicalChild = "instantiatesCanonical";

    private const string LastUpdatedChild = "lastUpdated";

    private static readonly IFhirSchemaProvider Schema = new R4CoreSchemaProvider();

    private static readonly SearchParameterDefinitionManager Definitions = new(Schema, NullLogger<SearchParameterDefinitionManager>.Instance);

    public static TheoryData<string, string> ReadFailures => new()
    {
        { CanonicalChild, "http://hl7.org/fhir/SearchParameter/CarePlan-instantiates-canonical" },
        { LastUpdatedChild, "http://hl7.org/fhir/SearchParameter/Resource-lastUpdated" },
    };

    [Theory]
    [MemberData(nameof(ReadFailures))]
    public void GivenAValueTheDecoratorCannotRead_WhenIndexedStrictly_ThenItIsAnEvaluationFailureOfItsParameter(string failingChild, string expectedUrl)
    {
        var failure = Should.Throw<SearchIndexingException>(() => ExtractStrictly(failingChild, new InvalidOperationException("adapter failure")));

        failure.SearchParameterUrl.ShouldBe(expectedUrl);
        failure.Stage.ShouldBe("Evaluation");
    }

    public static TheoryData<string, Exception> OperationFailures
    {
        get
        {
            var data = new TheoryData<string, Exception>();
            foreach (string failingChild in new[] { CanonicalChild, LastUpdatedChild })
            {
                data.Add(failingChild, new AggregateException(new OperationCanceledException()));
                data.Add(failingChild, new OutOfMemoryException());
                data.Add(failingChild, new InsufficientExecutionStackException());
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(OperationFailures))]
    public void GivenAReadThatStopsTheOperation_WhenIndexedStrictly_ThenItPropagatesUnwrapped(string failingChild, Exception failure)
    {
        var exception = Record.Exception(() => ExtractStrictly(failingChild, failure));

        exception.ShouldBeSameAs(failure);
    }

    private static IReadOnlyCollection<SearchIndexEntry> ExtractStrictly(string failingChild, Exception failure)
    {
        var inner = Substitute.For<IPolicySearchIndexer>();
        inner.Extract(Arg.Any<IElement>(), Arg.Any<SearchExtractionOptions>()).Returns([]);
        IPolicySearchIndexer indexer = failingChild == LastUpdatedChild
            ? new LastUpdatedSearchIndexer(inner, Definitions, NullLogger.Instance)
            : new CanonicalReferenceSearchIndexer(inner, Definitions);

        return indexer.Extract(CarePlanFailingWith(failingChild, failure), SearchExtractionOptions.Strict);
    }

    private static FailingChildElement CarePlanFailingWith(string failingChild, Exception failure) => new(
        ResourceJsonNode.Parse("""
            {"resourceType":"CarePlan","id":"c","meta":{"lastUpdated":"2020-01-01T00:00:00Z"},"status":"active","intent":"plan",
             "subject":{"reference":"Patient/p"},"instantiatesCanonical":["http://example.org/PlanDefinition/pd"]}
            """).ToElement(Schema),
        failingChild,
        failure);
}
