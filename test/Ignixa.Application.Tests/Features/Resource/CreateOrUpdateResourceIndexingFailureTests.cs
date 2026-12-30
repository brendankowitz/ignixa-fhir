using System.Text;
using Ignixa.Abstractions;
using Ignixa.Application.Features.Resource;
using Ignixa.Application.Infrastructure;
using Ignixa.Domain.Abstractions;
using Ignixa.Domain.Models;
using Ignixa.Models;
using Ignixa.Search.Indexing;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Validation.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.Core;
using Shouldly;

namespace Ignixa.Application.Tests.Features.Resource;

public class CreateOrUpdateResourceIndexingFailureTests
{
    public static TheoryData<Exception> HostFailures =>
    [
        new OperationCanceledException(),
        new OutOfMemoryException(),
        new InsufficientExecutionStackException(),
        new AggregateException(new OperationCanceledException()),
    ];

    [Theory]
    [MemberData(nameof(HostFailures))]
    public async Task GivenTheIndexerFailsWithAHostFailure_WhenHandlingTheRequest_ThenTheFailurePropagatesUnwrapped(Exception failure)
    {
        var thrown = await Record.ExceptionAsync(() => HandleAsync(_ => throw failure));

        thrown.ShouldBeSameAs(failure);
    }

    [Fact]
    public async Task GivenTheIndexerRejectsTheResource_WhenHandlingTheRequest_ThenTheFailureIsWrappedAsAnInvalidOperation()
    {
        var failure = new FormatException();

        var thrown = await Should.ThrowAsync<InvalidOperationException>(() => HandleAsync(_ => throw failure));

        thrown.InnerException.ShouldBeSameAs(failure);
    }

    [Fact]
    public async Task GivenTheRequestIsCancelledWhileIndexingTheProvenance_WhenHandlingTheRequest_ThenTheCancellationPropagates()
    {
        using var cancellation = new CancellationTokenSource();
        var failure = new OperationCanceledException(cancellation.Token);

        var thrown = await Record.ExceptionAsync(() => HandleAsync(
            IndexPatientThen(() =>
            {
                cancellation.Cancel();
                throw failure;
            }),
            new Provenance(),
            cancellation.Token));

        thrown.ShouldBeSameAs(failure);
    }

    [Fact]
    public async Task GivenTheProvenanceCannotBeIndexed_WhenHandlingTheRequest_ThenThePrimaryWriteSucceedsWithAWarning()
    {
        var result = await HandleAsync(IndexPatientThen(() => throw new FormatException()), new Provenance());

        result.OperationOutcomeBytes.ShouldNotBeNull();
    }

    // The first extraction is the Patient's; the next is the X-Provenance resource's.
    private static Func<CallInfo, IReadOnlyCollection<SearchIndexEntry>> IndexPatientThen(Func<IReadOnlyCollection<SearchIndexEntry>> provenance)
    {
        var calls = 0;
        return _ => ++calls == 1 ? [] : provenance();
    }

    private static Task<UpdateResult> HandleAsync(
        Func<CallInfo, IReadOnlyCollection<SearchIndexEntry>> extract,
        Provenance? provenance = null,
        CancellationToken cancellationToken = default)
    {
        var indexer = Substitute.For<IPolicySearchIndexer>();
        indexer.Extract(Arg.Any<IElement>()).Returns(extract);
        var repository = Substitute.For<IFhirRepository>();
        repository.CreateOrUpdateAsync(Arg.Any<ResourceWrapper>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var write = call.Arg<ResourceWrapper>();
                return new ValueTask<UpdateResult>(new UpdateResult(
                    new ResourceKey(write.ResourceType, write.ResourceId, "1", 1),
                    Encoding.UTF8.GetBytes($$"""{"resourceType":"{{write.ResourceType}}","id":"{{write.ResourceId}}"}"""),
                    DateTimeOffset.UtcNow)
                { IsCreated = true });
            });
        var handler = new CreateOrUpdateResourceHandler(
            TestWritePath.IsolatedPartition(),
            TestWritePath.Repositories(repository),
            TestWritePath.RequestContext(),
            TestWritePath.Versions(definitionsEventId: 11, indexer),
            _ => Substitute.For<IValidationSchemaResolver>(),
            new ResourceElementOrdering(new SerializationOptions()),
            TestConformanceBarrierRetryPolicy.Create(),
            NullLogger<CreateOrUpdateResourceHandler>.Instance);
        return handler.HandleAsync(
            new CreateOrUpdateResourceCommand(
                "Patient", "p1", ResourceJsonNode.Parse("""{"resourceType":"Patient","id":"p1"}"""), HttpMethod.Put, ProvenanceResource: provenance),
            cancellationToken);
    }
}
