// -------------------------------------------------------------------------------------------------
// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Data.Common;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using DurableTask.Core;
using Ignixa.Abstractions;
using Ignixa.Application.BackgroundOperations.Import.Models;
using Ignixa.Application.Features.Search;
using Ignixa.Application.Features.Conformance;
using Ignixa.Application.Infrastructure;
using Ignixa.Domain;
using Ignixa.Domain.Abstractions;
using Ignixa.Domain.Constants;
using Ignixa.Domain.Models;
using Ignixa.Search.Indexing;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Ignixa.Application.BackgroundOperations.Import.Activities;

/// <summary>
/// Streams a single NDJSON file through a Channel-based pipeline for high-throughput import.
/// Architecture matches streaming export (ExportWorkerActivity) and bundle processing (BundleChannelExecutor).
///
/// Pipeline:
/// 1. Producer thread: Downloads file and reads line-by-line, writes to Channel
/// 2. Consumer threads (8): Read from Channel, batch resources (100), execute BatchWriteAsync
/// 3. Bounded channel provides backpressure when consumers are slower than producer
///
/// Performance:
/// - Single file: 8 consumers × 100 resources/batch × 2.5 batches/sec ≈ 2,000 resources/sec
/// - Multi-file: Orchestration runs multiple instances in parallel for >10K resources/sec
/// </summary>
public class StreamingImportFileActivity : AsyncTaskActivity<StreamingImportFileInput, StreamingImportFileOutput>
{
    // GetNextTransactionIdAsync reserves 1,000 surrogate IDs in the SQL repository.
    private const int MaxBatchSize = 1000;
    private readonly IFhirRepositoryFactory _repositoryFactory;
    private readonly IFhirVersionContext _fhirVersionContext;
    private readonly ITenantConfigurationStore _tenantConfigurationStore;
    private readonly IBlobStorageClient _blobStorageClient;
    private readonly IConfiguration _configuration;
    private readonly IFhirRequestContextAccessor _fhirContextAccessor;
    private readonly ResourceElementOrdering _elementOrdering;
    private readonly ConformanceBarrierRetryPolicy _barrierRetryPolicy;
    private readonly ILogger<StreamingImportFileActivity> _logger;

    public StreamingImportFileActivity(
        IFhirRepositoryFactory repositoryFactory,
        IFhirVersionContext fhirVersionContext,
        ITenantConfigurationStore tenantConfigurationStore,
        IBlobStorageClient blobStorageClient,
        IConfiguration configuration,
        IFhirRequestContextAccessor fhirContextAccessor,
        ResourceElementOrdering elementOrdering,
        ConformanceBarrierRetryPolicy barrierRetryPolicy,
        ILogger<StreamingImportFileActivity> logger)
    {
        _repositoryFactory = repositoryFactory ?? throw new ArgumentNullException(nameof(repositoryFactory));
        _fhirVersionContext = fhirVersionContext ?? throw new ArgumentNullException(nameof(fhirVersionContext));
        _tenantConfigurationStore = tenantConfigurationStore ?? throw new ArgumentNullException(nameof(tenantConfigurationStore));
        _blobStorageClient = blobStorageClient ?? throw new ArgumentNullException(nameof(blobStorageClient));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _fhirContextAccessor = fhirContextAccessor ?? throw new ArgumentNullException(nameof(fhirContextAccessor));
        _elementOrdering = elementOrdering ?? throw new ArgumentNullException(nameof(elementOrdering));
        _barrierRetryPolicy = barrierRetryPolicy ?? throw new ArgumentNullException(nameof(barrierRetryPolicy));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task<StreamingImportFileOutput> ExecuteAsync(
        TaskContext context,
        StreamingImportFileInput input)
    {
        var stopwatch = Stopwatch.StartNew();

        _logger.LogInformation(
            "Starting streaming import: Job={JobId}, File={FileUrl}, Type={ResourceType}",
            input.JobId,
            input.FileUrl,
            input.ResourceType);

        // Validate import mode
        if (input.Mode != "InitialLoad" && input.Mode != "IncrementalLoad")
        {
            throw new InvalidOperationException(
                $"Invalid import mode: {input.Mode}. Supported modes: InitialLoad, IncrementalLoad");
        }

        var errors = new List<ImportErrorLogEntry>();
        var successCount = 0;

        // Establish the ambient request context for the duration of the activity so search indexing
        // resolves the same tenant-scoped base URIs the HTTP request path would have. Without this,
        // self-references are indexed as external here while the request path that first wrote them
        // collapsed them to internal, and the resource silently drops out of absolute-reference searches.
        var previousContext = _fhirContextAccessor.RequestContext;
        _fhirContextAccessor.RequestContext = FhirRequestContextFactory.CreateBackgroundContext(
            input.TenantId,
            resourceType: input.ResourceType);

        try
        {
            // Get tenant configuration to determine FHIR version
            var tenantConfig = await _tenantConfigurationStore.GetTenantConfigurationAsync(
                input.TenantId,
                CancellationToken.None);

            if (tenantConfig == null)
            {
                throw new InvalidOperationException($"Tenant {input.TenantId} not found or inactive");
            }

            // Resolve the tenant's configured FHIR version. Each batch acquires one definitions handle
            // containing the matching schema provider and indexer.
            var fhirVersion = FhirSpecificationExtensions.FromVersionString(tenantConfig.FhirVersion);

            // Read global configuration for consumer count
            var consumerCount = _configuration.GetValue<int>("Import:ConsumerCount", 8);
            if (consumerCount < 1) consumerCount = 1;
            var batchSize = Math.Clamp(input.BatchSize, 1, MaxBatchSize);

            // Create bounded channel for streaming resources from producer to consumers
            var channel = Channel.CreateBounded<ImportEntry>(
                new BoundedChannelOptions(input.ChannelCapacity)
                {
                    FullMode = BoundedChannelFullMode.Wait,  // Backpressure: producer waits if consumers are slow
                    SingleReader = false,  // Multiple consumers
                    SingleWriter = true    // Single producer
                });
            using var pipelineCancellation = new CancellationTokenSource();

            // Shared state for tracking results across consumers
            var successCountLock = new object();
            var errorsLock = new object();

            // Producer task: Download file and stream resources to channel
            var producerTask = Task.Run(async () =>
            {
                var completed = false;
                try
                {
                    await ProduceResourcesAsync(input.FileUrl, channel.Writer, pipelineCancellation.Token);
                    completed = true;
                }
                catch (OperationCanceledException) when (pipelineCancellation.IsCancellationRequested)
                {
                    // A failed consumer stops the producer; Task.WhenAll still propagates that failure.
                }
                finally
                {
                    channel.Writer.TryComplete();
                    if (!completed)
                    {
                        await pipelineCancellation.CancelAsync();
                    }
                    _logger.LogDebug("Producer completed for file {FileUrl}", input.FileUrl);
                }
            }, CancellationToken.None);

            // Consumer tasks: Read from channel, batch, and write to database
            // ConsumerCount is a global setting read from configuration
            // Each consumer gets its own repository instance (DbContext is not thread-safe)
            var consumerTasks = Enumerable.Range(0, consumerCount)
                .Select(consumerId => Task.Run(async () =>
                {
                    var localSuccessCount = 0;
                    var localErrors = new List<ImportErrorLogEntry>();

                    var completed = false;
                    try
                    {
                        var consumerRepository = await _repositoryFactory.GetRepositoryAsync(input.TenantId, CancellationToken.None);
                        await foreach (var entry in channel.Reader.ReadAllAsync(pipelineCancellation.Token))
                        {
                            pipelineCancellation.Token.ThrowIfCancellationRequested();
                            var definitionsHandle = _fhirVersionContext.GetDefinitionsHandle(fhirVersion, input.TenantId);
                            var batchEntries = new List<ImportEntry> { entry };
                            while (batchEntries.Count < batchSize &&
                                   channel.Reader.TryRead(out var nextEntry))
                            {
                                batchEntries.Add(nextEntry);
                            }

                            var preparedResources = batchEntries
                                .Select(batchEntry => PrepareResource(batchEntry, input.ResourceType, definitionsHandle, localErrors))
                                .OfType<PreparedResource>()
                                .ToList();

                            if (preparedResources.Count > 0)
                            {
                                pipelineCancellation.Token.ThrowIfCancellationRequested();

                                // Outside PrepareResource's parse-error catch: an ordering failure is a server
                                // defect and must fail the import rather than be reported as bad input.
                                foreach (var prepared in preparedResources)
                                {
                                    OrderForStorage(prepared.ResourceType, prepared.ResourceId, prepared.Resource, definitionsHandle.SchemaProvider);
                                }

                                _logger.LogDebug(
                                    "Consumer {ConsumerId} executing batch of {Count} resources",
                                    consumerId, preparedResources.Count);

                                var writtenCount = await WriteBatchAsync(
                                    consumerRepository,
                                    preparedResources,
                                    definitionsHandle,
                                    fhirVersion,
                                    input.TenantId,
                                    localErrors);
                                localSuccessCount += writtenCount;
                                _logger.LogDebug(
                                    "Consumer {ConsumerId} completed batch: {Count} resources written",
                                    consumerId, writtenCount);
                            }
                        }
                        completed = true;
                    }
                    catch (OperationCanceledException) when (pipelineCancellation.IsCancellationRequested)
                    {
                        // Another pipeline task failed; do not start more writes.
                    }
                    finally
                    {
                        if (!completed)
                        {
                            await pipelineCancellation.CancelAsync();
                        }
                        // Aggregate local results into shared state
                        lock (successCountLock)
                        {
                            successCount += localSuccessCount;
                        }

                        if (localErrors.Count > 0)
                        {
                            lock (errorsLock)
                            {
                                errors.AddRange(localErrors);
                            }
                        }

                        _logger.LogDebug(
                            "Consumer {ConsumerId} completed: {SuccessCount} success, {ErrorCount} errors",
                            consumerId,
                            localSuccessCount,
                            localErrors.Count);
                    }
                }, CancellationToken.None))
                .ToArray();

            // Wait for producer and all consumers to complete
            await Task.WhenAll(consumerTasks.Append(producerTask));

            stopwatch.Stop();

            _logger.LogInformation(
                "Streaming import completed: Job={JobId}, File={FileUrl}, Success={SuccessCount}, Errors={ErrorCount}, Duration={Duration:F2}s, Throughput={Throughput:F0} resources/sec",
                input.JobId,
                input.FileUrl,
                successCount,
                errors.Count,
                stopwatch.Elapsed.TotalSeconds,
                stopwatch.Elapsed.TotalSeconds > 0 ? successCount / stopwatch.Elapsed.TotalSeconds : 0);

            return new StreamingImportFileOutput
            {
                FileUrl = input.FileUrl,
                ResourceType = input.ResourceType,
                SuccessCount = successCount,
                ErrorCount = errors.Count,
                Duration = stopwatch.Elapsed,
                Errors = errors
            };
        }
        finally
        {
            stopwatch.Stop();
            _fhirContextAccessor.RequestContext = previousContext;
        }
    }

    /// <summary>
    /// Producer: Reads file from blob storage and streams resources to channel line-by-line.
    /// </summary>
    private async Task ProduceResourcesAsync(
        string fileUrl,
        ChannelWriter<ImportEntry> writer,
        CancellationToken cancellationToken)
    {
        _logger.LogDebug("Producer starting: {FileUrl}", fileUrl);

        // Use blob storage abstraction to read file
        // fileUrl is the blob path (e.g., "tenant/1/import/Patient.ndjson")
        var stream = await _blobStorageClient.ReadBlobAsync(fileUrl, cancellationToken);

        await using (stream)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);

            var lineNumber = 0;
            string? line;

            while ((line = await reader.ReadLineAsync(cancellationToken)) != null)
            {
                lineNumber++;

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue; // Skip empty lines
                }

                // Write to channel (blocks if channel is full - backpressure)
                await writer.WriteAsync(
                    new ImportEntry { LineNumber = lineNumber, ResourceJson = line },
                    cancellationToken);

                // Log progress periodically
                if (lineNumber % 10_000 == 0)
                {
                    _logger.LogDebug(
                        "Producer progress: {LineNumber} lines read from {FileUrl}",
                        lineNumber,
                        fileUrl);
                }
            }

            _logger.LogDebug(
                "Producer finished: {LineNumber} lines read from {FileUrl}",
                lineNumber,
                fileUrl);
        }
    }

    /// <summary>
    /// Writes one batch under the conformance barrier. The first attempt uses the indexes extracted with
    /// <paramref name="definitionsHandle"/>; a barrier rejection re-extracts every resource against the
    /// current definitions and retries once on a fresh transaction. A resource the current definitions
    /// cannot index is reported in <paramref name="errors"/> and left out of the retry.
    /// </summary>
    private async Task<int> WriteBatchAsync(
        IFhirRepository repository,
        IReadOnlyList<PreparedResource> resources,
        DefinitionsHandle definitionsHandle,
        FhirVersion fhirVersion,
        int tenantId,
        List<ImportErrorLogEntry> errors)
    {
        var attempt = 0;
        List<ImportErrorLogEntry> reindexErrors = [];
        var writtenCount = await _barrierRetryPolicy.ExecuteAsync(
            async ct =>
            {
                attempt++;
                var attemptHandle = attempt == 1 ? definitionsHandle : _fhirVersionContext.GetDefinitionsHandle(fhirVersion, tenantId);
                var attemptResources = resources;
                if (attempt > 1)
                {
                    reindexErrors = [];
                    attemptResources = resources
                        .Select(resource => Reindex(resource, attemptHandle, reindexErrors))
                        .OfType<PreparedResource>()
                        .ToList();
                }

                if (attemptResources.Count == 0)
                {
                    return 0;
                }

                // Surrogate ids are the transaction id plus this offset, so it is the resource's position in the
                // batch: a line number would run past the reserved range, and blank lines are not resource offsets.
                var operations = attemptResources
                    .Select((resource, entryIndex) => (resource.ResourceType, resource.ResourceId, resource.Resource, resource.SearchIndexes, "PUT", entryIndex))
                    .ToList();

                var transactionId = await repository.GetNextTransactionIdAsync(attemptHandle.DefinitionsEventId, ct);
                var keys = await repository.BatchWriteAsync(transactionId, operations, ct);
                try
                {
                    await repository.CommitTransactionAsync(transactionId, CancellationToken.None);
                }
                catch (Exception ex) when (ex is IOException or DbException or TimeoutException or InvalidOperationException or OperationCanceledException)
                {
                    throw new InvalidOperationException(
                        $"Import commit outcome is indeterminate for transaction {transactionId.Value} ({operations.Count} resources). {ex.Message}",
                        ex);
                }

                return keys.Count;
            },
            CancellationToken.None);

        errors.AddRange(reindexErrors);
        return writtenCount;
    }

    /// <summary>
    /// Re-extracts a prepared resource's indexes with <paramref name="handle"/>, or reports it in
    /// <paramref name="errors"/> and returns null when those definitions cannot index it.
    /// </summary>
    private PreparedResource? Reindex(PreparedResource resource, DefinitionsHandle handle, List<ImportErrorLogEntry> errors)
    {
        try
        {
            return resource with { SearchIndexes = ExtractSearchIndexes(resource.Resource, handle) };
        }
        catch (SearchIndexingException ex)
        {
            errors.Add(IndexingError(resource.ResourceType, resource.ResourceId, resource.Source, ex));
            return null;
        }
    }

    /// <summary>
    /// Orders a prepared resource, naming it in any failure so the offending resource can be found.
    /// </summary>
    private void OrderForStorage(
        string resourceType,
        string resourceId,
        ResourceJsonNode resource,
        IFhirSchemaProvider schemaProvider)
    {
        try
        {
            _elementOrdering.OrderForStorage(resource, schemaProvider);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Element ordering failed for {resourceType}/{resourceId}.", ex);
        }
    }

    /// <summary>
    /// Prepares a resource for batch write: parses JSON, extracts indices, generates ID if needed.
    /// Returns null, after adding the reason to <paramref name="errors"/>, when the resource cannot be imported.
    /// </summary>
    private PreparedResource? PrepareResource(
        ImportEntry entry,
        string expectedResourceType,
        DefinitionsHandle definitionsHandle,
        List<ImportErrorLogEntry> errors)
    {
        var resourceId = "unknown";
        try
        {
            // Parse JSON to ResourceJsonNode
            var jsonNode = JsonSourceNodeFactory.Parse(entry.ResourceJson);

            // Validate resource type matches expected type
            if (jsonNode.ResourceType != expectedResourceType)
            {
                errors.Add(new ImportErrorLogEntry
                {
                    ResourceType = expectedResourceType,
                    ResourceId = jsonNode.Id ?? "unknown",
                    ErrorCode = "InvalidResourceType",
                    ErrorMessage = $"Expected {expectedResourceType}, got {jsonNode.ResourceType}",
                    ResourceJson = entry.ResourceJson
                });
                return null;
            }

            // Generate ID if missing
            var id = jsonNode.Id;
            if (string.IsNullOrEmpty(id))
            {
                id = Guid.NewGuid().ToString("N");
                jsonNode.Id = id;
                _logger.LogDebug("Generated ID for {ResourceType}: {Id}", expectedResourceType, id);
            }

            resourceId = id;
            return new PreparedResource(expectedResourceType, resourceId, jsonNode, ExtractSearchIndexes(jsonNode, definitionsHandle), entry);
        }
        catch (SearchIndexingException ex)
        {
            errors.Add(IndexingError(expectedResourceType, resourceId, entry, ex));
            return null;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or InvalidOperationException)
        {
            _logger.LogError(ex, "Error parsing resource at line {LineNumber}", entry.LineNumber);
            errors.Add(new ImportErrorLogEntry
            {
                ResourceType = expectedResourceType,
                ResourceId = "unknown",
                ErrorCode = "ParseError",
                ErrorMessage = ex.Message,
                ResourceJson = entry.ResourceJson
            });
            return null;
        }
    }

    /// <summary>
    /// Extracts strictly: a resource stored without an index entry its search parameters define would be missed
    /// by searches, and reindexing would not repair it because it already carries the current definitions.
    /// </summary>
    private static IReadOnlyList<object> ExtractSearchIndexes(ResourceJsonNode resource, DefinitionsHandle handle) =>
        handle.Indexer.Extract((IElement)resource.ToElement(handle.SchemaProvider), SearchExtractionOptions.Strict).ToArray();

    /// <summary>
    /// Reports a resource the indexer rejected. Its message names the search parameter and the resource type but
    /// not the inner exception, whose message can quote resource values; the indexer has already logged it.
    /// </summary>
    private ImportErrorLogEntry IndexingError(string resourceType, string resourceId, ImportEntry entry, SearchIndexingException ex)
    {
        _logger.LogWarning(
            "Search indexing failed for {ResourceType}/{ResourceId} at line {LineNumber}: search parameter {SearchParameterUrl}, stage {Stage}",
            resourceType,
            resourceId,
            entry.LineNumber,
            ex.SearchParameterUrl,
            ex.Stage);
        return new ImportErrorLogEntry
        {
            ResourceType = resourceType,
            ResourceId = resourceId,
            ErrorCode = "IndexingError",
            ErrorMessage = $"Line {entry.LineNumber}: {ex.Message}",
            ResourceJson = entry.ResourceJson
        };
    }

    /// <summary>
    /// A resource ready to write. <see cref="Source"/> keeps the NDJSON line it came from, so a failure after
    /// preparation can still name it; the batch offset the repository needs is assigned at write time.
    /// </summary>
    private sealed record PreparedResource(
        string ResourceType,
        string ResourceId,
        ResourceJsonNode Resource,
        IReadOnlyList<object> SearchIndexes,
        ImportEntry Source);

    /// <summary>
    /// Internal struct for channel communication.
    /// </summary>
    private struct ImportEntry
    {
        public int LineNumber { get; init; }
        public required string ResourceJson { get; init; }
    }
}
