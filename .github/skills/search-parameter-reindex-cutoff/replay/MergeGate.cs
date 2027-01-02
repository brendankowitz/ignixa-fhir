using Ignixa.DataLayer.SqlServer;
using Microsoft.Data.SqlClient;

namespace Ignixa.SearchParameterReindexCutoffReplay;

/// <summary>
/// Passes every command to the real service, but holds the first MergeResources command after <see cref="Arm"/>
/// until <see cref="Release"/>. It stands in for a writer that is slow between allocating and merging.
/// </summary>
internal sealed class MergeGate(ISqlExecutionService inner) : ISqlExecutionService
{
    private readonly TaskCompletionSource<long> _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _armed;

    /// <summary>Completes with the transaction id once a merge is held.</summary>
    public Task<long> Held => _held.Task;

    public void Arm() => Interlocked.Exchange(ref _armed, 1);

    public void Release() => _released.TrySetResult();

    public async Task<int> ExecuteNonQueryAsync(
        int tenantId,
        SqlCommand command,
        CancellationToken cancellationToken,
        SqlCommandIdempotency idempotency = SqlCommandIdempotency.Idempotent)
    {
        await HoldMergeAsync(command, cancellationToken);
        return await inner.ExecuteNonQueryAsync(tenantId, command, cancellationToken, idempotency);
    }

    public async Task<IReadOnlyList<T>> ExecuteReaderAsync<T>(
        int tenantId,
        SqlCommand command,
        Func<SqlDataReader, T> readRow,
        CancellationToken cancellationToken,
        SqlCommandIdempotency idempotency = SqlCommandIdempotency.Idempotent)
    {
        await HoldMergeAsync(command, cancellationToken);
        return await inner.ExecuteReaderAsync(tenantId, command, readRow, cancellationToken, idempotency);
    }

    public Task<T> ExecuteInTransactionAsync<T>(
        int tenantId,
        Func<ISqlTransactionContext, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken) =>
        inner.ExecuteInTransactionAsync(tenantId, work, cancellationToken);

    public Task ExecuteInTransactionAsync(
        int tenantId,
        Func<ISqlTransactionContext, CancellationToken, Task> work,
        CancellationToken cancellationToken) =>
        inner.ExecuteInTransactionAsync(tenantId, work, cancellationToken);

    private async Task HoldMergeAsync(SqlCommand command, CancellationToken cancellationToken)
    {
        if (command.CommandText.Contains("EXEC dbo.MergeResources @AffectedRows", StringComparison.Ordinal) &&
            Interlocked.CompareExchange(ref _armed, 0, 1) == 1)
        {
            _held.SetResult((long)command.Parameters["@TransactionId"].Value);
            await _released.Task.WaitAsync(cancellationToken);
        }
    }
}
