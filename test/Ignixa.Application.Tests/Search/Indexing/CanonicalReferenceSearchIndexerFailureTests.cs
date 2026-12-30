// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable
#pragma warning disable IGNIXAEXP001 // CanonicalReferenceSearchIndexer is experimental.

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
/// Strict extraction through <see cref="CanonicalReferenceSearchIndexer"/>'s own canonical evaluation: an ordinary
/// failure names the parameter and stage, and a failure that stops the whole operation is never wrapped.
/// </summary>
public class CanonicalReferenceSearchIndexerFailureTests
{
    private static readonly IFhirSchemaProvider Schema = new R4CoreSchemaProvider();

    private static readonly SearchParameterDefinitionManager Definitions = new(Schema, NullLogger<SearchParameterDefinitionManager>.Instance);

    [Fact]
    public void GivenACanonicalThatCannotBeRead_WhenIndexedStrictly_ThenItIsAnEvaluationFailureOfThatParameter()
    {
        var failure = Should.Throw<SearchIndexingException>(
            () => Indexer().Extract(CarePlanFailingWith(new InvalidOperationException("adapter failure")), SearchExtractionOptions.Strict));

        failure.SearchParameterUrl.ShouldBe("http://hl7.org/fhir/SearchParameter/CarePlan-instantiates-canonical");
        failure.Stage.ShouldBe("Evaluation");
    }

    public static TheoryData<Exception> OperationFailures =>
    [
        new AggregateException(new OperationCanceledException()),
        new OutOfMemoryException(),
        new InsufficientExecutionStackException(),
    ];

    [Theory]
    [MemberData(nameof(OperationFailures))]
    public void GivenACanonicalReadThatStopsTheOperation_WhenIndexedStrictly_ThenItPropagatesUnwrapped(Exception failure)
    {
        var exception = Record.Exception(() => Indexer().Extract(CarePlanFailingWith(failure), SearchExtractionOptions.Strict));

        exception.ShouldBeSameAs(failure);
    }

    private static CanonicalReferenceSearchIndexer Indexer()
    {
        var inner = Substitute.For<IPolicySearchIndexer>();
        inner.Extract(Arg.Any<IElement>(), Arg.Any<SearchExtractionOptions>()).Returns([]);
        return new CanonicalReferenceSearchIndexer(inner, Definitions);
    }

    private static FailingChildElement CarePlanFailingWith(Exception failure) => new(
        ResourceJsonNode.Parse("""
            {"resourceType":"CarePlan","id":"c","status":"active","intent":"plan","subject":{"reference":"Patient/p"},
             "instantiatesCanonical":["http://example.org/PlanDefinition/pd"]}
            """).ToElement(Schema),
        "instantiatesCanonical",
        failure);
}
