using Ignixa.DataLayer.SqlServer;
using Microsoft.Data.SqlClient;

namespace Ignixa.SearchIncludePagingVerifier;

/// <summary>Runs the product's read commands unchanged on one database, without tenant lookup or retries. Searches never write.</summary>
internal sealed class DirectSqlExecution(string connectionString) : ISqlExecutionService
{
    public Action<string>? Trace { get; set; }

    public async Task<IReadOnlyList<TResult>> ExecuteReaderAsync<TResult>(
        int tenantId,
        SqlCommand command,
        Func<SqlDataReader, TResult> readRow,
        CancellationToken cancellationToken,
        SqlCommandIdempotency idempotency = SqlCommandIdempotency.Idempotent)
    {
        await using var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is SqlException or InvalidOperationException)
        {
            throw new DatabaseUnavailableException(exception);
        }

        command.Connection = connection;
        command.CommandTimeout = 120;

        var rows = new List<TResult>();
        await using SqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(readRow(reader));
        }

        Trace?.Invoke($"{command.CommandText}\n-- {string.Join(", ", command.Parameters.Cast<SqlParameter>().Select(p => $"{p.ParameterName}={p.Value}"))}\n-- rows: {string.Join("; ", rows)}\n");
        return rows;
    }

    public Task<int> ExecuteNonQueryAsync(int tenantId, SqlCommand command, CancellationToken cancellationToken, SqlCommandIdempotency idempotency = SqlCommandIdempotency.Idempotent)
        => throw new NotSupportedException();

    public Task<TResult> ExecuteInTransactionAsync<TResult>(int tenantId, Func<ISqlTransactionContext, CancellationToken, Task<TResult>> work, CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public Task ExecuteInTransactionAsync(int tenantId, Func<ISqlTransactionContext, CancellationToken, Task> work, CancellationToken cancellationToken)
        => throw new NotSupportedException();
}
