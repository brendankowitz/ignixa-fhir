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
using Ignixa.Application.Features.Conformance;
using Ignixa.Application.Features.Search;
using Ignixa.Application.Infrastructure;
using Ignixa.Domain;
using Ignixa.Domain.Abstractions;
using Ignixa.Domain.Constants;
using Ignixa.Domain.Models;
using Ignixa.FhirPath;
using Ignixa.Search.Indexing;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using WriteOperation = (string ResourceType, string ResourceId, Ignixa.Serialization.SourceNodes.ResourceJsonNode Resource,
    System.Collections.Generic.IReadOnlyList<object> SearchIndexes, string HttpMethod, int EntryIndex);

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
    private const int MaxIndexingAttempts = 3;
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
            if (consumerCount < 1)
                consumerCount = 1;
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
                            var resources = new List<ParsedResource>();
                            var nextEntry = entry;
                            var entriesRead = 0;
                            do
                            {
                                entriesRead++;
                                if (ParseResource(nextEntry, input.ResourceType, localErrors) is { } parsed)
                                {
                                    resources.Add(parsed);
                                }
                            }
                            while (entriesRead < batchSize && channel.Reader.TryRead(out nextEntry));

                            if (resources.Count > 0)
                            {
                                pipelineCancellation.Token.ThrowIfCancellationRequested();

                                _logger.LogDebug(
                                    "Consumer {ConsumerId} executing batch of {Count} resources",
                                    consumerId, resources.Count);

                                var writtenCount = await WriteBatchAsync(
                                    consumerRepository,
                                    resources,
                                    fhirVersion,
                                    input.TenantId,
                                    localErrors,
                                    pipelineCancellation.Token);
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
    /// Retries from the parsed rows, including any rejected by superseded definitions. Only the final
    /// attempt contributes errors to the file result.
    /// </summary>
    private async Task<int> WriteBatchAsync(
        IFhirRepository repository,
        IReadOnlyList<ParsedResource> resources,
        FhirVersion fhirVersion,
        int tenantId,
        List<ImportErrorLogEntry> errors,
        CancellationToken cancellationToken)
    {
        var attemptErrors = new List<ImportErrorLogEntry>();
        int written = await _barrierRetryPolicy.ExecuteAsync(
            async ct =>
            {
                var (handle, operations) = await IndexWithCurrentDefinitionsAsync(resources, fhirVersion, tenantId, attemptErrors, ct);
                if (operations.Count == 0)
                {
                    return 0;
                }

                ct.ThrowIfCancellationRequested();
                // Once allocation starts, finish the write even if a sibling consumer fails.
                var transactionId = await repository.GetNextTransactionIdAsync(handle.DefinitionsEventId, CancellationToken.None);

                // Ordering stamps provisional metadata on the retained rows, so it waits until the barrier has accepted the batch.
                try
                {
                    foreach (var operation in operations)
                    {
                        OrderForStorage(operation.ResourceType, operation.ResourceId, operation.Resource, handle.SchemaProvider);
                    }
                }
                catch (InvalidOperationException orderingFailure)
                {
                    await CloseUnwrittenTransactionAsync(repository, transactionId, orderingFailure);
                    throw;
                }

                var keys = await repository.BatchWriteAsync(transactionId, operations, CancellationToken.None);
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
            cancellationToken);
        errors.AddRange(attemptErrors);
        return written;
    }

    private async ValueTask<(DefinitionsHandle Handle, List<WriteOperation> Operations)> IndexWithCurrentDefinitionsAsync(
        IReadOnlyList<ParsedResource> resources,
        FhirVersion fhirVersion,
        int tenantId,
        List<ImportErrorLogEntry> attemptErrors,
        CancellationToken cancellationToken)
    {
        var handle = _fhirVersionContext.GetDefinitionsHandle(fhirVersion, tenantId);
        for (int attempt = 0; attempt < MaxIndexingAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var operations = IndexBatch(resources, handle, attemptErrors);
            if (attemptErrors.Count == 0)
            {
                return (handle, operations);
            }

            // An all-rejected batch never reaches the SQL barrier, even on a barrier retry.
            await _barrierRetryPolicy.SynchronizeAsync(cancellationToken);
            var current = _fhirVersionContext.GetDefinitionsHandle(fhirVersion, tenantId);
            if (current.DefinitionsEventId == handle.DefinitionsEventId && current.PublicationSequence == handle.PublicationSequence)
            {
                return (handle, operations);
            }

            handle = current;
        }

        throw new ConformanceStaleException(_barrierRetryPolicy.RetryAfter,
            new InvalidOperationException($"Import definitions changed during all {MaxIndexingAttempts} indexing attempts."));
    }

    /// <summary>
    /// Completes an allocation that wrote nothing, as the transaction watcher would once it stalled, so it does not
    /// hold back visibility or a reindex drain. If that fails, <paramref name="failure"/> still surfaces and the
    /// watcher completes the allocation later.
    /// </summary>
    private async Task CloseUnwrittenTransactionAsync(IFhirRepository repository, TransactionId transactionId, Exception failure)
    {
        try
        {
            await repository.CommitTransactionAsync(transactionId, CancellationToken.None);
        }
        catch (Exception closeFailure)
        {
            failure.Data["Ignixa.TransactionCompletionFailure"] = closeFailure;
            _logger.LogError(closeFailure,
                "Failed to close unwritten import transaction {TransactionId}; original {FailureType} will be rethrown",
                transactionId.Value, failure.GetType().Name);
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
    /// Parse and assign an ID once, before any attempt to index the batch.
    /// </summary>
    private ParsedResource? ParseResource(
        ImportEntry entry,
        string expectedResourceType,
        List<ImportErrorLogEntry> errors)
    {
        try
        {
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

            return new ParsedResource(jsonNode, entry.LineNumber);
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

    private List<WriteOperation> IndexBatch(
        IReadOnlyList<ParsedResource> resources,
        DefinitionsHandle handle,
        List<ImportErrorLogEntry> errors)
    {
        errors.Clear();
        var operations = new List<WriteOperation>(resources.Count);
        foreach (var (resource, lineNumber) in resources)
        {
            string message;
            try
            {
                var element = resource.ToElement(handle.SchemaProvider);
                var indexes = handle.Indexer.Extract(element, SearchExtractionOptions.Strict);
                // SQL reserves a contiguous surrogate ID range. File lines are not offsets into it.
                operations.Add((resource.ResourceType, resource.Id, resource, indexes.ToArray(), "PUT", operations.Count));
                continue;
            }
            catch (SearchIndexingException ex)
            {
                message = ex.Message;
            }
            catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or InvalidOperationException)
            {
                _logger.LogError("Index extraction failed at line {LineNumber}: {Detail}", lineNumber, LogSafeText.DescribeWithoutMessages(ex));
                message = "Index extraction failed.";
            }

            // Activity results enter durable history. Neither the input row nor the inner exception belongs there.
            errors.Add(new ImportErrorLogEntry
            {
                ResourceType = resource.ResourceType,
                ResourceId = resource.Id,
                ErrorCode = "IndexingError",
                ErrorMessage = $"Line {lineNumber}: {message}",
                ResourceJson = string.Empty
            });
        }

        return operations;
    }

    private readonly record struct ParsedResource(ResourceJsonNode Resource, int LineNumber);

    /// <summary>
    /// Internal struct for channel communication.
    /// </summary>
    private struct ImportEntry
    {
        public int LineNumber { get; init; }
        public required string ResourceJson { get; init; }
    }
}
