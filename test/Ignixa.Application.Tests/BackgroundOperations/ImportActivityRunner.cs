using System.Text;
using System.Text.Json;
using DurableTask.Core;
using Ignixa.Abstractions;
using Ignixa.Application.BackgroundOperations.Import.Activities;
using Ignixa.Application.BackgroundOperations.Import.Models;
using Ignixa.Application.Features.Search;
using Ignixa.Application.Infrastructure;
using Ignixa.Application.Tests.Features;
using Ignixa.Conformance.Events.Abstractions;
using Ignixa.Domain.Abstractions;
using Ignixa.Domain.Models;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Ignixa.Application.Tests.BackgroundOperations;

/// <summary>Imports NDJSON into R4 tenant 1 through the streaming file route.</summary>
internal static class ImportActivityRunner
{
    private const string Patient = """{"resourceType":"Patient","id":"p1"}""";

    /// <summary>A repository that allocates transaction 1 and stores every write as <c>Patient/p1</c>.</summary>
    public static IFhirRepository WritingRepository()
    {
        var repository = Substitute.For<IFhirRepository>();
        repository.GetNextTransactionIdAsync(Arg.Any<long>(), Arg.Any<CancellationToken>()).Returns(new TransactionId(1));
        repository.BatchWriteAsync(
                Arg.Any<TransactionId>(),
                Arg.Any<IReadOnlyList<(string resourceType, string resourceId, ResourceJsonNode resource, IReadOnlyList<object> searchIndexes, string httpMethod, int entryIndex)>>(),
                Arg.Any<CancellationToken>())
            .Returns([new ResourceKey("Patient", "p1")]);
        return repository;
    }

    public static async Task<StreamingImportFileOutput> RunAsync(IFhirVersionContext versions, IFhirRepository repository) =>
        JsonSerializer.Deserialize<StreamingImportFileOutput>(await RunActivityAsync(versions, repository))!;

    public static async Task<StreamingImportFileOutput> RunBatchAsync(
        IFhirVersionContext versions, IFhirRepository repository, string[] lines,
        string resourceType = "Patient", ISourceEventStore? eventStore = null)
    {
        // The consumer drains only immediately available rows. Let the producer fill the channel first.
        var stream = new BatchStream(Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n"));
        var repositories = TestWritePath.Repositories(repository);
        repositories.GetRepositoryAsync(1, Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await stream.Completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return repository;
        });
        return JsonSerializer.Deserialize<StreamingImportFileOutput>(
            await RunActivityAsync(versions, repositories, stream, lines.Length, resourceType, eventStore))!;
    }

    /// <summary>Runs the activity over a file holding <paramref name="fileLines"/> copies of the patient.</summary>
    public static Task<string> RunActivityAsync(IFhirVersionContext versions, IFhirRepository repository, int fileLines = 1) =>
        RunActivityAsync(versions, TestWritePath.Repositories(repository),
            new MemoryStream(Encoding.UTF8.GetBytes(string.Join('\n', Enumerable.Repeat(Patient, fileLines)) + "\n")), batchSize: 1);

    private static Task<string> RunActivityAsync(
        IFhirVersionContext versions, IFhirRepositoryFactory repositories, Stream stream, int batchSize,
        string resourceType = "Patient", ISourceEventStore? eventStore = null)
    {
        var tenants = Substitute.For<ITenantConfigurationStore>();
        tenants.GetTenantConfigurationAsync(1, Arg.Any<CancellationToken>())
            .Returns(new TenantConfiguration { TenantId = 1, DisplayName = "Import", FhirVersion = "4.0" });
        var blobs = Substitute.For<IBlobStorageClient>();
        blobs.ReadBlobAsync("input.ndjson", Arg.Any<CancellationToken>()).Returns(stream);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Import:ConsumerCount"] = "1" })
            .Build();
        return new StreamingImportFileActivity(repositories, versions, tenants, blobs, configuration,
                new FhirRequestContextAccessor(), new ResourceElementOrdering(new SerializationOptions()),
                TestConformanceBarrierRetryPolicy.Create(eventStore), NullLogger<StreamingImportFileActivity>.Instance)
            .RunAsync(new TaskContext(new OrchestrationInstance { InstanceId = "job" }), Serialize(new StreamingImportFileInput
            {
                JobId = "job", TenantId = 1, FileUrl = "input.ndjson", ResourceType = resourceType,
                Mode = "IncrementalLoad", BatchSize = batchSize, ChannelCapacity = batchSize
            }));
    }

    private static string Serialize(object input) => JsonSerializer.Serialize(new[] { input });

    private sealed class BatchStream(byte[] data) : MemoryStream(data)
    {
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            Completed.TrySetResult();
        }
    }
}
