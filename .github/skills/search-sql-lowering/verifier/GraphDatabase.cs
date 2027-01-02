using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Ignixa.Search.Sql;
using Microsoft.Data.SqlClient;

namespace Ignixa.SearchSqlLoweringVerifier;

/// <summary>A throwaway SQL Server database built from the repository's own DDL and holding every world.</summary>
internal sealed partial class GraphDatabase : IAsyncDisposable
{
    // The server collation in docker-compose.test.yml. Set here instead, because polling a server that is still
    // changing its own collation can hang its startup.
    private const string Collation = "Latin1_General_100_CI_AS_SC_UTF8";

    private static readonly string[] DdlScripts =
    [
        "Storage/PartitionFunction_ResourceTypeId.sql",
        "Storage/PartitionScheme_ResourceTypeId.sql",
        "Tables/Resource.sql",
        "Tables/TokenSearchParam.sql",
        "Tables/ReferenceSearchParam.sql",
    ];

    private readonly string _serverConnectionString;
    private readonly string _connectionString;
    private readonly string _name = $"IgnixaLowering_{Guid.NewGuid():N}";

    private GraphDatabase(string serverConnectionString)
    {
        _serverConnectionString = serverConnectionString;
        _connectionString = new SqlConnectionStringBuilder(serverConnectionString) { InitialCatalog = _name }.ConnectionString;
    }

    public static async Task<GraphDatabase> CreateAsync(
        string serverConnectionString,
        string repositoryRoot,
        IReadOnlyList<World> worlds,
        QueryCompiler compiler,
        CancellationToken cancellationToken)
    {
        await WaitForServerAsync(serverConnectionString, cancellationToken);
        var database = new GraphDatabase(serverConnectionString);
        await ExecuteAsync(
            serverConnectionString,
            $"CREATE DATABASE [{database._name}] COLLATE {Collation}; ALTER DATABASE [{database._name}] SET RECOVERY SIMPLE;",
            cancellationToken);

        try
        {
            string ddlDirectory = Path.Combine(repositoryRoot, "src", "DataLayer", "Ignixa.DataLayer.SqlServer.Database");
            foreach (string script in DdlScripts)
            {
                string text = await File.ReadAllTextAsync(Path.Combine(ddlDirectory, script), cancellationToken);
                foreach (string batch in GoSeparator().Split(text).Where(b => !string.IsNullOrWhiteSpace(b)))
                {
                    await ExecuteAsync(database._connectionString, batch, cancellationToken);
                }
            }

            await database.LoadAsync(worlds, compiler, cancellationToken);
            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs emitted SQL unchanged and returns its (T1, Sid1) rows, duplicates included.</summary>
    public async Task<List<(short Type, long SurrogateId)>> RunAsync(CompiledSearch compiled, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is SqlException or InvalidOperationException)
        {
            throw new DatabaseUnavailableException(exception);
        }

        await using SqlCommand command = connection.CreateCommand();
        command.CommandText = compiled.Sql;
        command.CommandTimeout = 120;
        foreach (var parameter in compiled.Parameters)
        {
            command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        }

        var rows = new List<(short, long)>();
        await using SqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add((reader.GetInt16(0), reader.GetInt64(1)));
        }

        return rows;
    }

    public async ValueTask DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        await ExecuteAsync(
            _serverConnectionString,
            $"ALTER DATABASE [{_name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_name}];",
            CancellationToken.None);
    }

    private static async Task WaitForServerAsync(string connectionString, CancellationToken cancellationToken)
    {
        const int MaxAttempts = 60;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await ExecuteAsync(connectionString, "SELECT 1", cancellationToken);
                return;
            }
            catch (SqlException) when (attempt < MaxAttempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using SqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static DataTable CreateTable(params (string Name, Type Type)[] columns)
    {
        var table = new DataTable { Locale = CultureInfo.InvariantCulture };
        foreach ((string name, Type type) in columns)
        {
            table.Columns.Add(name, type);
        }

        return table;
    }

    private async Task LoadAsync(IReadOnlyList<World> worlds, QueryCompiler compiler, CancellationToken cancellationToken)
    {
        using DataTable resources = CreateTable(
            ("ResourceTypeId", typeof(short)),
            ("ResourceId", typeof(string)),
            ("Version", typeof(int)),
            ("IsHistory", typeof(bool)),
            ("ResourceSurrogateId", typeof(long)),
            ("IsDeleted", typeof(bool)),
            ("RawResource", typeof(byte[])));
        using DataTable tokens = CreateTable(
            ("ResourceTypeId", typeof(short)),
            ("ResourceSurrogateId", typeof(long)),
            ("SearchParamId", typeof(short)),
            ("Code", typeof(string)));
        using DataTable references = CreateTable(
            ("ResourceTypeId", typeof(short)),
            ("ResourceSurrogateId", typeof(long)),
            ("SearchParamId", typeof(short)),
            ("BaseUri", typeof(string)),
            ("ReferenceResourceTypeId", typeof(short)),
            ("ReferenceResourceId", typeof(string)));

        byte[] raw = [1];
        foreach (GraphResource resource in worlds.SelectMany(w => w.Resources))
        {
            short type = FixedSymbolResolver.TypeId(resource.Type);

            // Every resource also has a superseded version. MergeResources removes that version's index rows.
            resources.Rows.Add(type, resource.Id, 1, true, resource.SurrogateId + World.SupersededOffset, false, raw);
            resources.Rows.Add(type, resource.Id, 2, false, resource.SurrogateId, resource.Deleted, raw);

            short tokenParameter = compiler.ParameterId(resource.Type, resource.Type == "Observation" ? "code" : "email");
            foreach (string code in resource.Codes)
            {
                tokens.Rows.Add(type, resource.SurrogateId, tokenParameter, code);
            }

            foreach (Edge edge in resource.Edges)
            {
                references.Rows.Add(
                    type,
                    resource.SurrogateId,
                    compiler.ParameterId(resource.Type, edge.Parameter),
                    edge.External ? "http://other.example/fhir/" : DBNull.Value,
                    FixedSymbolResolver.TypeId(edge.TargetType),
                    edge.TargetId);
            }
        }

        await BulkCopyAsync("dbo.Resource", resources, cancellationToken);
        await BulkCopyAsync("dbo.TokenSearchParam", tokens, cancellationToken);
        await BulkCopyAsync("dbo.ReferenceSearchParam", references, cancellationToken);
        await ExecuteAsync(_connectionString, "EXEC sp_updatestats", cancellationToken);
    }

    private async Task BulkCopyAsync(string tableName, DataTable rows, CancellationToken cancellationToken)
    {
        using var copy = new SqlBulkCopy(_connectionString) { DestinationTableName = tableName, BulkCopyTimeout = 300 };
        foreach (DataColumn column in rows.Columns)
        {
            copy.ColumnMappings.Add(column.ColumnName, column.ColumnName);
        }

        await copy.WriteToServerAsync(rows, cancellationToken);
    }

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoSeparator();
}
