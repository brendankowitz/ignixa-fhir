using Microsoft.Data.SqlClient;

namespace Ignixa.SearchDuringUpdateReplay;

/// <summary>
/// Holds update locks on one resource's rows in dbo.StringSearchParam, from a separate transaction. MergeResources waits
/// for them when it comes to delete those rows, so it stops with the dbo.TokenSearchParam rows already deleted and none
/// of the new rows inserted. Searches read past an update lock. No product code or schema is changed.
/// </summary>
internal sealed class RowHold : IAsyncDisposable
{
    private const string BlockedSql = """
        SELECT r.session_id, r.wait_type, ISNULL(OBJECT_NAME(p.object_id), r.wait_resource) + '.' + ISNULL(i.name, '?')
        FROM sys.dm_exec_requests r
        LEFT JOIN sys.dm_tran_locks l ON l.request_session_id = r.session_id AND l.request_status = 'WAIT'
        LEFT JOIN sys.partitions p ON p.hobt_id = l.resource_associated_entity_id
        LEFT JOIN sys.indexes i ON i.object_id = p.object_id AND i.index_id = p.index_id
        WHERE r.blocking_session_id = @Blocker
        """;

    private readonly SqlConnection _connection;
    private readonly SqlTransaction _transaction;

    private RowHold(SqlConnection connection)
    {
        _connection = connection;
        _transaction = connection.BeginTransaction();
    }

    public int SessionId => _connection.ServerProcessId;

    public static async Task<RowHold> TakeAsync(ReplayFixture fixture, string patientId)
    {
        var hold = new RowHold(await fixture.ConnectAsync());
        await using var command = ReplayFixture.Command(hold._connection, hold._transaction, """
            SELECT COUNT(*) FROM dbo.StringSearchParam WITH (UPDLOCK, ROWLOCK)
            WHERE ResourceTypeId = (SELECT ResourceTypeId FROM dbo.ResourceType WHERE Name = 'Patient')
              AND ResourceSurrogateId = (SELECT ResourceSurrogateId FROM dbo.Resource
                                         WHERE ResourceId = @Id AND IsHistory = 0)
            """, ("@Id", patientId));
        if ((int)(await command.ExecuteScalarAsync())! == 0)
        {
            await hold.DisposeAsync();
            throw new InvalidOperationException($"Patient/{patientId} has no dbo.StringSearchParam row.");
        }

        return hold;
    }

    /// <summary>The session waiting for <paramref name="blocker"/>, with what it waits for, or null if none is yet.</summary>
    public static async Task<(short SessionId, string Resource)?> BlockedByAsync(ReplayFixture fixture, int blocker)
    {
        await using var connection = await fixture.ConnectAsync();
        await using var command = ReplayFixture.Command(connection, null, BlockedSql, ("@Blocker", blocker));
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? (reader.GetInt16(0), $"{reader.GetString(2)} ({reader.GetString(1)})") : null;
    }

    public async Task ReleaseAsync() => await _transaction.RollbackAsync();

    public async ValueTask DisposeAsync()
    {
        await _transaction.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
