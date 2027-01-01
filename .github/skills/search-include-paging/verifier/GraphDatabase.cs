using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Ignixa.DataLayer.SqlServer.Compression;
using Ignixa.Serialization.SourceNodes;
using Microsoft.Data.SqlClient;
using Microsoft.IO;

namespace Ignixa.SearchIncludePagingVerifier;

/// <summary>A throwaway SQL Server database built from the repository's own DDL and holding every graph.</summary>
internal sealed partial class GraphDatabase : IAsyncDisposable
{
    private const string Collation = "Latin1_General_100_CI_AS_SC_UTF8";

    private static readonly string[] DdlScripts =
    [
        "Storage/PartitionFunction_ResourceTypeId.sql",
        "Storage/PartitionScheme_ResourceTypeId.sql",
        "Tables/ResourceType.sql",
        "Tables/SearchParam.sql",
        "Tables/System.sql",
        "Tables/Resource.sql",
        "Tables/TokenSearchParam.sql",
        "Tables/ReferenceSearchParam.sql",
        "Tables/DateTimeSearchParam.sql",
    ];

    private readonly string _serverConnectionString;
    private readonly string _name = $"IgnixaPaging_{Guid.NewGuid():N}";

    private GraphDatabase(string serverConnectionString)
    {
        _serverConnectionString = serverConnectionString;
        ConnectionString = new SqlConnectionStringBuilder(serverConnectionString) { InitialCatalog = _name }.ConnectionString;
    }

    public string ConnectionString { get; }

    public static async Task<GraphDatabase> CreateAsync(string serverConnectionString, string repositoryRoot, CancellationToken cancellationToken)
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
                    await ExecuteAsync(database.ConnectionString, batch, cancellationToken);
                }
            }

            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    public async Task LoadAsync(IReadOnlyList<World> worlds, Func<string, string> parameterUrl, CancellationToken cancellationToken)
    {
        await ExecuteAsync(ConnectionString, "INSERT dbo.ResourceType (Name) VALUES ('Observation')", cancellationToken);
        short type = await IdentityAsync("SELECT ResourceTypeId FROM dbo.ResourceType", cancellationToken);
        short code = await AddParameterAsync(parameterUrl("code"), cancellationToken);
        short hasMember = await AddParameterAsync(parameterUrl("has-member"), cancellationToken);
        short date = await AddParameterAsync(parameterUrl("date"), cancellationToken);

        using DataTable resources = CreateTable(
            ("ResourceTypeId", typeof(short)), ("ResourceId", typeof(string)), ("Version", typeof(int)), ("IsHistory", typeof(bool)),
            ("ResourceSurrogateId", typeof(long)), ("IsDeleted", typeof(bool)), ("RawResource", typeof(byte[])));
        using DataTable tokens = CreateTable(
            ("ResourceTypeId", typeof(short)), ("ResourceSurrogateId", typeof(long)), ("SearchParamId", typeof(short)), ("Code", typeof(string)));
        using DataTable references = CreateTable(
            ("ResourceTypeId", typeof(short)), ("ResourceSurrogateId", typeof(long)), ("SearchParamId", typeof(short)),
            ("ReferenceResourceTypeId", typeof(short)), ("ReferenceResourceId", typeof(string)));
        using DataTable dates = CreateTable(
            ("ResourceTypeId", typeof(short)), ("ResourceSurrogateId", typeof(long)), ("SearchParamId", typeof(short)),
            ("StartDateTime", typeof(DateTime)), ("EndDateTime", typeof(DateTime)), ("IsLongerThanADay", typeof(bool)),
            ("IsMin", typeof(bool)), ("IsMax", typeof(bool)));

        var compressor = new GzipResourceCompressor(new RecyclableMemoryStreamManager());
        foreach (World world in worlds)
        {
            for (int i = 0; i < World.Size; i++)
            {
                long surrogateId = World.SurrogateId(world.Number, i);
                byte[] raw = compressor.SerializeAndCompress(ResourceJsonNode.Parse($$"""{"resourceType":"Observation","id":"{{world.Id(i)}}"}"""));
                resources.Rows.Add(type, world.Id(i), 1, false, surrogateId, false, raw);
                tokens.Rows.Add(type, surrogateId, code, world.Code);
                if (world.Day(i) is { } day)
                {
                    var start = new DateTime(2024, 1, day, 0, 0, 0, DateTimeKind.Utc);
                    dates.Rows.Add(type, surrogateId, date, start, start.AddDays(1).AddTicks(-1), false, true, true);
                }
            }

            foreach ((int from, int to) in world.Edges)
            {
                references.Rows.Add(type, World.SurrogateId(world.Number, from), hasMember, type, world.Id(to));
            }
        }

        await BulkCopyAsync("dbo.Resource", resources, cancellationToken);
        await BulkCopyAsync("dbo.TokenSearchParam", tokens, cancellationToken);
        await BulkCopyAsync("dbo.ReferenceSearchParam", references, cancellationToken);
        await BulkCopyAsync("dbo.DateTimeSearchParam", dates, cancellationToken);
        await ExecuteAsync(ConnectionString, "EXEC sp_updatestats", cancellationToken);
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

    private async Task<short> AddParameterAsync(string url, CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            ConnectionString,
            $"INSERT dbo.SearchParam (Uri, Status, LastUpdated, IsPartiallySupported) VALUES ('{url}', 'Enabled', SYSDATETIMEOFFSET(), 0)",
            cancellationToken);
        return await IdentityAsync($"SELECT SearchParamId FROM dbo.SearchParam WHERE Uri = '{url}'", cancellationToken);
    }

    private async Task<short> IdentityAsync(string sql, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using SqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return (short)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private async Task BulkCopyAsync(string tableName, DataTable rows, CancellationToken cancellationToken)
    {
        using var copy = new SqlBulkCopy(ConnectionString) { DestinationTableName = tableName, BulkCopyTimeout = 300 };
        foreach (DataColumn column in rows.Columns)
        {
            copy.ColumnMappings.Add(column.ColumnName, column.ColumnName);
        }

        await copy.WriteToServerAsync(rows, cancellationToken);
    }

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoSeparator();
}
