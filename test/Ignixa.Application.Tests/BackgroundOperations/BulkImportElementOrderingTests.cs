// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License. See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

using System.Text;
using System.Text.Json;
using DurableTask.Core;
using Ignixa.Abstractions;
using Ignixa.Application.BackgroundOperations.Import.Activities;
using Ignixa.Application.BackgroundOperations.Import.Models;
using Ignixa.Application.Features.Search;
using Ignixa.Application.Infrastructure;
using Ignixa.Application.Tests.Features;
using Ignixa.Domain.Abstractions;
using Ignixa.Domain.Exceptions;
using Ignixa.Domain.Models;
using Ignixa.Search.Indexing;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Generated;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Ignixa.Application.Tests.BackgroundOperations;

public class BulkImportElementOrderingTests
{
    [Fact]
    public async Task GivenOrderingEnabled_WhenImportingUnorderedResource_ThenWrittenResourceIsSpecOrdered()
    {
        string[]? written = await ImportAsync("{\"active\":true,\"id\":\"p1\",\"resourceType\":\"Patient\"}");

        written.ShouldBe(["resourceType", "id", "meta", "active"]);
    }

    [Fact]
    public async Task GivenOrderingEnabledAndNumericMetaVersionId_WhenImporting_ThenResourceIsStillWritten()
    {
        string[]? written = await ImportAsync("{\"active\":true,\"meta\":{\"versionId\":3},\"id\":\"p1\",\"resourceType\":\"Patient\"}");

        written.ShouldBe(["resourceType", "id", "meta", "active"]);
    }

    [Fact]
    public async Task GivenOrderingEnabled_WhenTheBarrierRejectsTheFirstAllocation_ThenTheRetryIndexesTheResourceAsImported()
    {
        // Ordering stamps a provisional meta; a definition that reads meta must see the row as it was imported on every attempt.
        var indexer = TestWritePath.Indexer();
        indexer.Extract(Arg.Any<IElement>(), SearchExtractionOptions.Strict).Returns(call => call.Arg<IElement>().Children("meta").Count > 0
            ? throw new SearchIndexingException("reads-meta", "Patient", "Evaluation", new InvalidOperationException())
            : Array.Empty<SearchIndexEntry>());

        string[]? written = await ImportAsync("{\"resourceType\":\"Patient\",\"id\":\"p1\",\"active\":true}", indexer, rejectFirstAllocation: true);

        written.ShouldBe(["resourceType", "id", "meta", "active"]);
        indexer.Received(2).Extract(Arg.Any<IElement>(), SearchExtractionOptions.Strict);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenOrderingEnabled_WhenARowCannotBeOrdered_ThenTheBatchFailsWithThatErrorAndItsTransactionIsClosed(bool closeFails)
    {
        var repository = Substitute.For<IFhirRepository>();
        repository.GetNextTransactionIdAsync(Arg.Any<long>(), Arg.Any<CancellationToken>()).Returns(new TransactionId(7));
        if (closeFails)
            repository.CommitTransactionAsync(Arg.Any<TransactionId>(), Arg.Any<CancellationToken>()).Returns(ValueTask.FromException(new TimeoutException()));

        // Duplicate keys parse, but cannot be put into element order.
        var failure = await Should.ThrowAsync<DurableTask.Core.Exceptions.TaskFailureException>(
            () => ImportAsync("{\"resourceType\":\"Patient\",\"id\":\"p1\",\"photo\":[{\"title\":\"x\",\"title\":\"y\"}]}", repository: repository));

        failure.Message.ShouldContain("Element ordering failed for Patient/p1.");
        await repository.Received(1).CommitTransactionAsync(new TransactionId(7), Arg.Any<CancellationToken>());
        await repository.DidNotReceiveWithAnyArgs().BatchWriteAsync(default, default!, default);
    }

    private static string[] PropertyNames(ResourceJsonNode resource) =>
        System.Text.Json.Nodes.JsonNode.Parse(resource.SerializeToString())!.AsObject().Select(property => property.Key).ToArray();

    /// <returns>The written resource's property names, read when storage receives it.</returns>
    private static async Task<string[]?> ImportAsync(
        string ndjsonLine, ISearchIndexer? indexer = null, bool rejectFirstAllocation = false, IFhirRepository? repository = null)
    {
        var tenants = Substitute.For<ITenantConfigurationStore>();
        tenants.GetTenantConfigurationAsync(1, Arg.Any<CancellationToken>()).Returns(
            new TenantConfiguration { TenantId = 1, DisplayName = "Bulk import test tenant", FhirVersion = "4.0" });
        var versions = TestWritePath.Versions(definitionsEventId: 0, indexer);
        string[]? written = null;
        repository ??= DefaultRepository(rejectFirstAllocation, resource => written = PropertyNames(resource));
        var factory = Substitute.For<IFhirRepositoryFactory>();
        factory.GetRepositoryAsync(1, Arg.Any<CancellationToken>()).Returns(repository);
        var blobs = Substitute.For<IBlobStorageClient>();
        blobs.ReadBlobAsync("input.ndjson", Arg.Any<CancellationToken>())
            .Returns(new MemoryStream(Encoding.UTF8.GetBytes(ndjsonLine + "\n")));
        var activity = new StreamingImportFileActivity(factory, versions, tenants, blobs,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Import:ConsumerCount"] = "1" }).Build(),
            new FhirRequestContextAccessor(), new ResourceElementOrdering(new SerializationOptions { OrderElementsOnWrite = true }),
            TestConformanceBarrierRetryPolicy.Create(), NullLogger<StreamingImportFileActivity>.Instance);
        var input = new StreamingImportFileInput
        {
            JobId = "job", TenantId = 1, FileUrl = "input.ndjson", ResourceType = "Patient",
            Mode = "IncrementalLoad", BatchSize = 1, ChannelCapacity = 1
        };

        await activity.RunAsync(new TaskContext(new OrchestrationInstance { InstanceId = "job" }), JsonSerializer.Serialize(new[] { input }));

        return written;
    }

    private static IFhirRepository DefaultRepository(bool rejectFirstAllocation, Action<ResourceJsonNode> onWrite)
    {
        var repository = Substitute.For<IFhirRepository>();
        repository.GetNextTransactionIdAsync(Arg.Any<long>(), Arg.Any<CancellationToken>()).Returns(
            _ => rejectFirstAllocation ? throw new StaleConformanceDefinitionsException(101, 0, 1) : new TransactionId(1),
            _ => new TransactionId(1));
        repository.BatchWriteAsync(
                Arg.Any<TransactionId>(),
                Arg.Do<IReadOnlyList<(string, string, ResourceJsonNode resource, IReadOnlyList<object>, string, int)>>(operations => onWrite(operations[0].resource)),
                Arg.Any<CancellationToken>())
            .Returns(new[] { new ResourceKey("Patient", "p1") });
        return repository;
    }
}
