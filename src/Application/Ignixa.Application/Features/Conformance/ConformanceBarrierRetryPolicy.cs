using Ignixa.Domain.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ignixa.Application.Features.Conformance;

public sealed class ConformanceBarrierRetryPolicy(
    ConformanceRefresher conformanceRefresher,
    IOptions<ConformanceTransitionOptions> transitionOptions,
    ILogger<ConformanceBarrierRetryPolicy> logger)
{
    // ConformanceTransitionOptionsValidator guarantees a positive sync interval.
    private readonly TimeSpan _retryAfter = TimeSpan.FromSeconds(transitionOptions.Value.SyncIntervalSeconds);

    /// <summary>Catch up before rejecting a write that failed extraction and cannot reach the allocation barrier.</summary>
    public Task<long> SynchronizeAsync(CancellationToken cancellationToken) =>
        conformanceRefresher.SynchronizeAsync(cancellationToken);

    public async Task<TResult> ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);

        try
        {
            return await operation(cancellationToken);
        }
        catch (StaleConformanceDefinitionsException firstRejection)
        {
            logger.LogWarning(
                firstRejection,
                "Write transaction {TransactionId} was rejected by the conformance barrier; refreshing and retrying once",
                firstRejection.TransactionId);
        }

        try
        {
            await SynchronizeAsync(cancellationToken);
            var result = await operation(cancellationToken);
            ConformanceMetrics.RecordBarrierRejection("retried_ok");
            return result;
        }
        catch (StaleConformanceDefinitionsException secondRejection)
        {
            ConformanceMetrics.RecordBarrierRejection("failed");
            logger.LogWarning(
                secondRejection,
                "Write transaction {TransactionId} remained behind the conformance barrier after one refresh",
                secondRejection.TransactionId);
            throw new ConformanceStaleException(_retryAfter, secondRejection);
        }
        catch
        {
            ConformanceMetrics.RecordBarrierRejection("failed");
            throw;
        }
    }
}
