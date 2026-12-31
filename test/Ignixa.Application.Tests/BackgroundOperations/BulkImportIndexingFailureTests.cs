using Ignixa.Abstractions;
using Ignixa.Application.Features.Search;
using Ignixa.Application.Tests.Features;
using Ignixa.Domain.Abstractions;
using Ignixa.Domain.Exceptions;
using Ignixa.Domain.Models;
using Ignixa.Search.Definition;
using Ignixa.Search.Indexing;
using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Specification.Generated;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using static Ignixa.Application.Tests.BackgroundOperations.ImportActivityRunner;
using WriteOperation = (string resourceType, string resourceId, Ignixa.Serialization.SourceNodes.ResourceJsonNode resource,
    System.Collections.Generic.IReadOnlyList<object> searchIndexes, string httpMethod, int entryIndex);

namespace Ignixa.Application.Tests.BackgroundOperations;

public class BulkImportIndexingFailureTests
{
    [Fact]
    public async Task GivenR4QuestionnaireResponseItems_WhenImported_ThenOnlyMarkedAnswersAreIndexedAsItemSubjects()
    {
        using var context = new FhirVersionContext(NullLoggerFactory.Instance,
            new SearchParameterResolutionOptions(), NullFhirBaseUriProvider.Instance);
        var writes = new List<IReadOnlyList<WriteOperation>>();
        const string response = """{"resourceType":"QuestionnaireResponse","id":"q","status":"completed","item":[""" +
            """{"linkId":"1","extension":[{"url":"http://hl7.org/fhir/StructureDefinition/questionnaireresponse-isSubject","valueBoolean":true}],"answer":[{"valueReference":{"reference":"Patient/marked"}}]},""" +
            """{"linkId":"2","answer":[{"valueReference":{"reference":"Patient/other"}}]}]}""";

        var result = await RunBatchAsync(context, EchoingRepository(writes), [response], "QuestionnaireResponse");

        result.Errors.ShouldBeEmpty();
        result.SuccessCount.ShouldBe(1);
        writes.ShouldHaveSingleItem().ShouldHaveSingleItem().searchIndexes.OfType<SearchIndexEntry>()
            .Where(entry => entry.SearchParameter.Code == "item-subject")
            .ShouldHaveSingleItem().Value.ShouldBeOfType<ReferenceSearchValue>().ResourceId.ShouldBe("marked");
    }

    [Theory]
    [InlineData(73, 1)]
    [InlineData(72, 2)]
    public async Task GivenEveryRowRejectedByStaleDefinitions_WhenDefinitionsChange_ThenTheBatchIsRecovered(long eventId, long publication)
    {
        var stale = TestWritePath.Indexer();
        stale.Extract(Arg.Any<IElement>(), SearchExtractionOptions.Strict).Returns(_ => throw IndexingFailure());
        var current = TestWritePath.Indexer();
        var versions = TestWritePath.Versions(72, stale);
        var schema = new R4CoreSchemaProvider();
        versions.GetDefinitionsHandle(FhirVersion.R4, 1).Returns(
            new DefinitionsHandle(stale, schema, 72, 1),
            new DefinitionsHandle(current, schema, eventId, publication));
        var repository = WritingRepository();
        var events = TestConformanceRefresher.EmptyEventStore();

        var result = await RunBatchAsync(versions, repository, [Patient("p1")], eventStore: events);

        result.Errors.ShouldBeEmpty();
        result.SuccessCount.ShouldBe(1);
        _ = events.Received(1).ReadFromAsync(0, Arg.Any<CancellationToken>());
        current.Received(1).Extract(Arg.Any<IElement>(), SearchExtractionOptions.Strict);
        await repository.Received(1).GetNextTransactionIdAsync(eventId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GivenAnInitialRejection_WhenTheBarrierForcesAnotherRefresh_ThenAllParsedRowsAreRetried()
    {
        var stale = TestWritePath.Indexer();
        var calls = 0;
        stale.Extract(Arg.Any<IElement>(), SearchExtractionOptions.Strict)
            .Returns(_ => ++calls == 1 ? throw IndexingFailure() : Array.Empty<SearchIndexEntry>());
        var current = TestWritePath.Indexer();
        var versions = TestWritePath.Versions(72, stale);
        var original = new DefinitionsHandle(stale, new R4CoreSchemaProvider(), 72);
        versions.GetDefinitionsHandle(FhirVersion.R4, 1).Returns(original, original, original with { Indexer = current, DefinitionsEventId = 73 });
        var writes = new List<IReadOnlyList<WriteOperation>>();
        var repository = EchoingRepository(writes);
        repository.GetNextTransactionIdAsync(72, Arg.Any<CancellationToken>())
            .Returns<ValueTask<TransactionId>>(_ => throw new StaleConformanceDefinitionsException(101, 72, 73));

        var result = await RunBatchAsync(versions, repository, [Patient("p1"), Patient("p2")]);

        result.ErrorCount.ShouldBe(0);
        result.SuccessCount.ShouldBe(2);
        current.Received(2).Extract(Arg.Any<IElement>(), SearchExtractionOptions.Strict);
        writes.ShouldHaveSingleItem().Select(operation => (operation.resourceId, operation.entryIndex))
            .ShouldBe([("p1", 0), ("p2", 1)]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnotherPublicationDuringRetry_WhenTheRetryRejectsEveryRow_ThenTheLatestDefinitionsAreUsed(bool barrierRetry)
    {
        var rejecting = TestWritePath.Indexer();
        rejecting.Extract(Arg.Any<IElement>(), SearchExtractionOptions.Strict).Returns(_ => throw IndexingFailure());
        var first = barrierRetry ? TestWritePath.Indexer() : rejecting;
        var latest = TestWritePath.Indexer();
        var versions = TestWritePath.Versions(72, first);
        var schema = new R4CoreSchemaProvider();
        versions.GetDefinitionsHandle(FhirVersion.R4, 1).Returns(
            new DefinitionsHandle(first, schema, 72, 1),
            new DefinitionsHandle(rejecting, schema, 73, 2),
            new DefinitionsHandle(latest, schema, 73, 3));
        var repository = WritingRepository();
        if (barrierRetry)
        {
            repository.GetNextTransactionIdAsync(72, Arg.Any<CancellationToken>())
                .Returns<ValueTask<TransactionId>>(_ => throw new StaleConformanceDefinitionsException(101, 72, 73));
        }

        var result = await RunAsync(versions, repository);

        result.Errors.ShouldBeEmpty();
        result.SuccessCount.ShouldBe(1);
        latest.Received(1).Extract(Arg.Any<IElement>(), SearchExtractionOptions.Strict);
        await repository.Received(1).GetNextTransactionIdAsync(73, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GivenContinuouslyChangingDefinitions_WhenAllRowsAreRejected_ThenTheBatchFailsWithoutWriting()
    {
        var rejecting = TestWritePath.Indexer();
        rejecting.Extract(Arg.Any<IElement>(), SearchExtractionOptions.Strict).Returns(_ => throw IndexingFailure());
        var versions = TestWritePath.Versions(72, rejecting);
        var initial = new DefinitionsHandle(rejecting, new R4CoreSchemaProvider(), 72, 1);
        versions.GetDefinitionsHandle(FhirVersion.R4, 1).Returns(initial,
            initial with { PublicationSequence = 2 },
            initial with { PublicationSequence = 3 },
            initial with { PublicationSequence = 4 });
        var repository = WritingRepository();

        var failure = await Should.ThrowAsync<Exception>(() => RunAsync(versions, repository));

        failure.ToString().ShouldContain("Conformance definitions changed");
        await repository.DidNotReceiveWithAnyArgs().GetNextTransactionIdAsync(default, default);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnInvalidBirthDate_WhenIndexingInitiallyOrAfterRefresh_ThenOnlyTheValidPatientIsWritten(bool refresh)
    {
        using var context = new FhirVersionContext(NullLoggerFactory.Instance,
            new SearchParameterResolutionOptions(), NullFhirBaseUriProvider.Instance);
        DefinitionsHandle current = context.GetDefinitionsHandle(FhirVersion.R4, 1) with { DefinitionsEventId = 73 };
        var versions = TestWritePath.Versions(73, current.Indexer);
        var writes = new List<IReadOnlyList<WriteOperation>>();
        var repository = EchoingRepository(writes);
        if (refresh)
        {
            var stale = new DefinitionsHandle(TestWritePath.Indexer(), current.SchemaProvider, 72);
            versions.GetDefinitionsHandle(FhirVersion.R4, 1).Returns(stale, current);
            repository.GetNextTransactionIdAsync(72, Arg.Any<CancellationToken>())
                .Returns<ValueTask<TransactionId>>(_ => throw new StaleConformanceDefinitionsException(101, 72, 73));
        }
        const string invalid = """{"resourceType":"Patient","id":"bad","birthDate":"not-a-date"}""";
        const string valid = """{"resourceType":"Patient","id":"good","birthDate":"2000-01-01"}""";

        var result = await RunBatchAsync(versions, repository, [string.Empty, invalid, valid]);

        result.SuccessCount.ShouldBe(1);
        result.ErrorCount.ShouldBe(1);
        var written = writes.SelectMany(batch => batch).ShouldHaveSingleItem();
        written.resourceId.ShouldBe("good");
        written.entryIndex.ShouldBe(0);
        written.searchIndexes.OfType<SearchIndexEntry>().ShouldContain(e => e.SearchParameter.Code == "birthdate");
        var error = result.Errors.ShouldHaveSingleItem();
        error.ResourceId.ShouldBe("bad");
        error.ErrorCode.ShouldBe("IndexingError");
        error.ErrorMessage.ShouldStartWith("Line 2: ");
        error.ErrorMessage.ShouldContain("http://hl7.org/fhir/SearchParameter/individual-birthdate");
        error.ErrorMessage.ShouldContain("Conversion");
        error.ErrorMessage.ShouldNotContain("not-a-date");
        error.ResourceJson.ShouldBeEmpty();
        await repository.Received(1).GetNextTransactionIdAsync(73, Arg.Any<CancellationToken>());
        if (refresh)
        {
            await repository.Received(1).GetNextTransactionIdAsync(72, Arg.Any<CancellationToken>());
        }
    }

    [Fact]
    public async Task GivenANineDigitFractionAndALeapSecond_WhenImported_ThenTheFractionIndexesAtTickPrecisionAndTheLeapSecondIsAnIndexingError()
    {
        using var context = new FhirVersionContext(NullLoggerFactory.Instance,
            new SearchParameterResolutionOptions(), NullFhirBaseUriProvider.Instance);
        var writes = new List<IReadOnlyList<WriteOperation>>();
        const string nineDigits = """{"resourceType":"Observation","id":"fine","status":"final","code":{"text":"x"},"effectiveDateTime":"2016-12-31T23:59:59.999999999Z"}""";
        const string leapSecond = """{"resourceType":"Observation","id":"leap","status":"final","code":{"text":"x"},"effectiveDateTime":"2016-12-31T23:59:60Z"}""";

        var result = await RunBatchAsync(context, EchoingRepository(writes), [nineDigits, leapSecond], "Observation");

        result.SuccessCount.ShouldBe(1);
        var written = writes.SelectMany(batch => batch).ShouldHaveSingleItem();
        written.resourceId.ShouldBe("fine");
        var date = written.searchIndexes.OfType<SearchIndexEntry>().Where(e => e.SearchParameter.Code == "date")
            .ShouldHaveSingleItem().Value.ShouldBeOfType<DateTimeSearchValue>();
        date.Start.ShouldBe(new DateTimeOffset(2016, 12, 31, 23, 59, 59, TimeSpan.Zero).AddTicks(9_999_999));
        var error = result.Errors.ShouldHaveSingleItem();
        error.ResourceId.ShouldBe("leap");
        error.ErrorCode.ShouldBe("IndexingError");
        error.ErrorMessage.ShouldContain("Conversion");
    }

    [Theory]
    [InlineData("Organization", """{"resourceType":"Organization","id":"r1","name":" "}""", "name")]
    [InlineData("CodeSystem", """{"resourceType":"CodeSystem","id":"r1","status":"draft","content":"complete","version":" "}""", "version")]
    [InlineData("ValueSet", """{"resourceType":"ValueSet","id":"r1","status":"draft","description":" "}""", "description")]
    [InlineData("Patient", """{"resourceType":"Patient","id":"r1","managingOrganization":{"reference":" ","display":"Acme"}}""", "organization")]
    public async Task GivenAWhitespaceOnlyString_WhenImported_ThenTheResourceIsWrittenWithoutThatEntry(string resourceType, string resource, string code)
    {
        using var context = new FhirVersionContext(NullLoggerFactory.Instance,
            new SearchParameterResolutionOptions(), NullFhirBaseUriProvider.Instance);
        var writes = new List<IReadOnlyList<WriteOperation>>();

        var result = await RunBatchAsync(context, EchoingRepository(writes), [resource], resourceType);

        result.Errors.ShouldBeEmpty();
        writes.SelectMany(batch => batch).ShouldHaveSingleItem()
            .searchIndexes.OfType<SearchIndexEntry>().ShouldNotContain(e => e.SearchParameter.Code == code);
    }

    [Fact]
    public async Task GivenIndexExtractionFailure_WhenImportRuns_ThenResourceIsReportedAsAnError()
    {
        var indexer = Substitute.For<IPolicySearchIndexer>();
        indexer.Extract(Arg.Any<IElement>(), Arg.Any<SearchExtractionOptions>())
            .Returns(_ => throw new InvalidOperationException("Index extraction failed for private-value"));

        var result = await RunAsync(TestWritePath.Versions(0, indexer), WritingRepository());

        result.SuccessCount.ShouldBe(0);
        result.ErrorCount.ShouldBe(1);
        var error = result.Errors.ShouldHaveSingleItem();
        error.ErrorCode.ShouldBe("IndexingError");
        error.ErrorMessage.ShouldContain("Index extraction failed");
        error.ErrorMessage.ShouldNotContain("private-value");
        error.ResourceJson.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenImport_WhenExtracting_ThenItAsksForStrictExtraction()
    {
        var indexer = TestWritePath.Indexer();
        var events = TestConformanceRefresher.EmptyEventStore();

        await RunBatchAsync(TestWritePath.Versions(0, indexer), WritingRepository(), [Patient("p1")], eventStore: events);

        indexer.Received(1).Extract(Arg.Any<IElement>(), SearchExtractionOptions.Strict);
        indexer.DidNotReceive().Extract(Arg.Any<IElement>());
        _ = events.DidNotReceiveWithAnyArgs().ReadFromAsync(default, default);
    }

    [Fact]
    public async Task GivenAnIndexingFailure_WhenSynchronizationFails_ThenTheImportFailsRatherThanRejectingTheRow()
    {
        var indexer = TestWritePath.Indexer();
        indexer.Extract(Arg.Any<IElement>(), SearchExtractionOptions.Strict).Returns(_ => throw IndexingFailure());
        var events = TestConformanceRefresher.EmptyEventStore();
        events.ReadFromAsync(0, Arg.Any<CancellationToken>()).Returns(_ => throw new IOException("refresh unavailable"));
        var repository = WritingRepository();

        var failure = await Should.ThrowAsync<Exception>(() =>
            RunBatchAsync(TestWritePath.Versions(0, indexer), repository, [Patient("p1")], eventStore: events));

        failure.ToString().ShouldContain("refresh unavailable");
        await repository.DidNotReceiveWithAnyArgs().GetNextTransactionIdAsync(default, default);
    }

    [Fact]
    public async Task GivenASearchParameterFailsToIndex_WhenImporting_ThenTheResourceIsAnIndexingErrorAndIsNotWritten()
    {
        var indexer = Substitute.For<IPolicySearchIndexer>();
        indexer.Extract(Arg.Any<IElement>(), Arg.Any<SearchExtractionOptions>()).Returns(_ => throw IndexingFailure());
        var repository = WritingRepository();

        var result = await RunAsync(TestWritePath.Versions(0, indexer), repository);

        result.SuccessCount.ShouldBe(0);
        result.ErrorCount.ShouldBe(1);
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
        var writes = new List<IReadOnlyList<WriteOperation>>();
        var repository = EchoingRepository(writes);

        var result = await RunBatchAsync(TestWritePath.Versions(0, indexer), repository, [Patient("p1"), string.Empty, Patient("p2"), Patient("p3")]);

        result.SuccessCount.ShouldBe(2);
        result.ErrorCount.ShouldBe(1);
        var error = result.Errors.ShouldHaveSingleItem();
        error.ResourceId.ShouldBe("p2");
        error.ErrorMessage.ShouldStartWith("Line 3: ");
        writes.ShouldHaveSingleItem().Select(operation => (operation.resourceId, operation.entryIndex))
            .ShouldBe([("p1", 0), ("p3", 1)]);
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
        result.ErrorCount.ShouldBe(1);
        result.Errors.ShouldHaveSingleItem().ErrorCode.ShouldBe("IndexingError");
        await repository.DidNotReceive().GetNextTransactionIdAsync(73, Arg.Any<CancellationToken>());
        await repository.DidNotReceiveWithAnyArgs().BatchWriteAsync(default, default!, default);
    }

    private static SearchIndexingException IndexingFailure() =>
        new("http://hl7.org/fhir/SearchParameter/Patient-birthdate", "Patient", "Conversion", new FormatException("not-a-date"));

    private static string Patient(string id) => $$"""{"resourceType":"Patient","id":"{{id}}"}""";

    /// <summary>A repository that stores every write under the keys it was given and records each batch.</summary>
    private static IFhirRepository EchoingRepository(List<IReadOnlyList<WriteOperation>> writes)
    {
        var repository = Substitute.For<IFhirRepository>();
        repository.GetNextTransactionIdAsync(Arg.Any<long>(), Arg.Any<CancellationToken>()).Returns(new TransactionId(1));
        repository.BatchWriteAsync(
                Arg.Any<TransactionId>(),
                Arg.Any<IReadOnlyList<WriteOperation>>(),
                Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var operations = call.Arg<IReadOnlyList<WriteOperation>>();
                writes.Add(operations.ToList());
                return operations.Select(operation => new ResourceKey(operation.resourceType, operation.resourceId)).ToList();
            });
        return repository;
    }
}
