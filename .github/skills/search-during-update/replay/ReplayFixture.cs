using Ignixa.Api.E2ETests._Infrastructure;
using Ignixa.DataLayer.SqlServer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace Ignixa.SearchDuringUpdateReplay;

/// <summary>The unmodified server on its own SQL Server database, with a second connection to watch and hold locks.</summary>
public sealed class ReplayFixture : IgnixaApiFixture
{
    private string _connectionString = string.Empty;

    internal async Task StartAsync(bool rowVersioning)
    {
        await InitializeAsync();
        var settings = Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
        _connectionString = settings["Tenants:Configurations:1:Storage:ConnectionString"]!;
        if (rowVersioning)
        {
            await ExecuteAsync("DECLARE @sql nvarchar(400) = N'ALTER DATABASE ' + QUOTENAME(DB_NAME()) + N' SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE'; EXEC (@sql);");
            SqlConnection.ClearAllPools();
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        builder.UseSetting("SqlServer:AutomaticSchemaDeploymentEnabled", "true");
        base.ConfigureWebHost(builder);
    }

    internal async Task<SqlConnection> ConnectAsync()
    {
        var connection = new SqlConnection(new SqlConnectionStringBuilder(_connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    internal async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await ConnectAsync();
        await using var command = Command(connection, null, sql, parameters);
        await command.ExecuteNonQueryAsync();
    }

    internal async Task<IReadOnlyList<string>> QueryAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await ConnectAsync();
        await using var command = Command(connection, null, sql, parameters);
        await using var reader = await command.ExecuteReaderAsync();
        List<string> rows = [];
        while (await reader.ReadAsync())
        {
            rows.Add(Convert.ToString(reader[0], System.Globalization.CultureInfo.InvariantCulture)!);
        }

        return rows;
    }

    internal static SqlCommand Command(
        SqlConnection connection,
        SqlTransaction? transaction,
        string sql,
        params (string Name, object Value)[] parameters)
    {
#pragma warning disable CA2100 // Literal queries from this project.
        var command = new SqlCommand(sql, connection, transaction);
#pragma warning restore CA2100
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }
}
