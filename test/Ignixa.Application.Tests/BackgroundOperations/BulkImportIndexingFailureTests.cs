using Ignixa.Abstractions;
using Ignixa.Application.Features.Search;
using Ignixa.Application.Tests.Features;
using Ignixa.Domain.Abstractions;
using Ignixa.Domain.Exceptions;
using Ignixa.Domain.Models;
using Ignixa.Search.Indexing;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Generated;
using NSubstitute;
using Shouldly;
using static Ignixa.Application.Tests.BackgroundOperations.ImportActivityRunner;

namespace Ignixa.Application.Tests.BackgroundOperations;

public class BulkImportIndexingFailureTests
{
    [Fact]
    public async Task GivenIndexExtractionFailure_WhenImportRuns_ThenResourceIsReportedAsAnError()
    {
        var indexer = Substitute.For<IPolicySearchIndexer>();
        indexer.Extract(Arg.Any<IElement>(), Arg.Any<SearchExtractionOptions>())
            .Returns(_ => throw new InvalidOperationException("Index extraction failed"));

        var result = await RunAsync(TestWritePath.Versions(0, indexer), WritingRepository());

        result.SuccessCount.ShouldBe(0);
        result.ErrorCount.ShouldBe(1);
        result.Errors.Single().ErrorMessage.ShouldContain("Index extraction failed");
    }

    [Fact]
    public async Task GivenImport_WhenExtracting_ThenItAsksForStrictExtraction()
    {
        var indexer = TestWritePath.Indexer();

        await RunAsync(TestWritePath.Versions(0, indexer), WritingRepository());

        indexer.Received(1).Extract(Arg.Any<IElement>(), SearchExtractionOptions.Strict);
        indexer.DidNotReceive().Extract(Arg.Any<IElement>());
    }

    [Fact]
    public async Task GivenASearchParameterFailsToIndex_WhenImporting_ThenTheResourceIsAnIndexingErrorAndIsNotWritten()
    {
        var indexer = Substitute.For<IPolicySearchIndexer>();
        indexer.Extract(Arg.Any<IElement>(), Arg.Any<SearchExtractionOptions>()).Returns(_ => throw IndexingFailure());
        var repository = WritingRepository();

        var result = await RunAsync(TestWritePath.Versions(0, indexer), repository);

        result.SuccessCount.ShouldBe(0);
        var error = result.Errors.ShouldHaveSingleItem();
        error.ErrorCode.ShouldBe("IndexingError");
        error.ResourceType.ShouldBe("Patient");
        error.ResourceId.ShouldBe("p1");
        error.ErrorMessage.ShouldBe("Line 1: " + IndexingFailure().Message);
        await repository.DidNotReceiveWithAnyArgs().BatchWriteAsync(default, default!, default);
    }

    [Fact]
    public async Task GivenAFailureAfterABlankLine_WhenImportingInBatches_ThenTheErrorNamesTheFileLineAndWriteOffsetsStayDense()
    {
        var indexer = Substitute.For<IPolicySearchIndexer>();
        var extractions = 0;
        indexer.Extract(Arg.Any<IElement>(), Arg.Any<SearchExtractionOptions>()).Returns(_ =>
            Interlocked.Increment(ref extractions) == 2 ? throw IndexingFailure() : Array.Empty<SearchIndexEntry>());
        var writes = new List<IReadOnlyList<(string resourceType, string resourceId, ResourceJsonNode resource, IReadOnlyList<object> searchIndexes, string httpMethod, int entryIndex)>>();
        var repository = EchoingRepository(writes);

        var result = await RunAsync(TestWritePath.Versions(0, indexer), repository, [Patient("p1"), string.Empty, Patient("p2"), Patient("p3")], batchSize: 3);

        result.SuccessCount.ShouldBe(2);
        var error = result.Errors.ShouldHaveSingleItem();
        error.ResourceId.ShouldBe("p2");
        error.ErrorMessage.ShouldStartWith("Line 3: ");
        writes.SelectMany(batch => batch).Select(operation => operation.resourceId).ShouldBe(["p1", "p3"]);
        writes.ShouldAllBe(batch => batch.Select(operation => operation.entryIndex).SequenceEqual(Enumerable.Range(0, batch.Count)));
    }

    [Fact]
    public async Task GivenTheBarrierRejectsABatch_WhenTheFreshDefinitionsCannotIndexAResource_ThenItIsAnIndexingErrorAndNothingIsWritten()
    {
        var indexer = Substitute.For<IPolicySearchIndexer>();
        var extractions = 0;
        indexer.Extract(Arg.Any<IElement>(), Arg.Any<SearchExtractionOptions>()).Returns(_ =>
            Interlocked.Increment(ref extractions) == 1 ? Array.Empty<SearchIndexEntry>() : throw IndexingFailure());
        var versions = TestWritePath.Versions(72, indexer);
        versions.GetDefinitionsHandle(FhirVersion.R4, 1).Returns(
            new DefinitionsHandle(indexer, new R4CoreSchemaProvider(), 72),
            new DefinitionsHandle(indexer, new R4CoreSchemaProvider(), 73));
        var repository = WritingRepository();
        repository.GetNextTransactionIdAsync(72, Arg.Any<CancellationToken>())
            .Returns<ValueTask<TransactionId>>(_ => throw new StaleConformanceDefinitionsException(101, 72, 73));

        var result = await RunAsync(versions, repository);

        result.SuccessCount.ShouldBe(0);
        result.Errors.ShouldHaveSingleItem().ErrorCode.ShouldBe("IndexingError");
        await repository.DidNotReceive().GetNextTransactionIdAsync(73, Arg.Any<CancellationToken>());
        await repository.DidNotReceiveWithAnyArgs().BatchWriteAsync(default, default!, default);
    }

    private static SearchIndexingException IndexingFailure() =>
        new("http://hl7.org/fhir/SearchParameter/Patient-birthdate", "Patient", "Conversion", new FormatException("not-a-date"));

    private static string Patient(string id) => $$"""{"resourceType":"Patient","id":"{{id}}"}""";

    /// <summary>A repository that stores every write under the keys it was given and records each batch.</summary>
    private static IFhirRepository EchoingRepository(
        List<IReadOnlyList<(string resourceType, string resourceId, ResourceJsonNode resource, IReadOnlyList<object> searchIndexes, string httpMethod, int entryIndex)>> writes)
    {
        var repository = Substitute.For<IFhirRepository>();
        repository.GetNextTransactionIdAsync(Arg.Any<long>(), Arg.Any<CancellationToken>()).Returns(new TransactionId(1));
        repository.BatchWriteAsync(
                Arg.Any<TransactionId>(),
                Arg.Any<IReadOnlyList<(string resourceType, string resourceId, ResourceJsonNode resource, IReadOnlyList<object> searchIndexes, string httpMethod, int entryIndex)>>(),
                Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var operations = call.Arg<IReadOnlyList<(string resourceType, string resourceId, ResourceJsonNode resource, IReadOnlyList<object> searchIndexes, string httpMethod, int entryIndex)>>();
                writes.Add(operations.ToList());
                return operations.Select(operation => new ResourceKey(operation.resourceType, operation.resourceId)).ToList();
            });
        return repository;
    }
}
