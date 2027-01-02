using Ignixa.TransactionFullUrlReferencesVerifier;
using Microsoft.Data.SqlClient;

// Usage: <Ignixa.Web output directory> <scratch directory> <known findings file>
var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TEST_SQL_CONNECTION_STRING"));
var master = connection.ConnectionString;
var database = $"TransactionFullUrl_{Guid.NewGuid():N}";
var known = (await File.ReadAllLinesAsync(args[2])).Where(line => line.Length > 0 && line[0] != '#').ToHashSet(StringComparer.Ordinal);
await ExecuteAsync($"CREATE DATABASE [{database}]");
connection.InitialCatalog = database;
Server? server = null;
try
{
    server = await Server.StartAsync(args[0], args[1], connection.ConnectionString);
    var checker = new Checker(server, ReadVersionsAsync);
    List<Violation> violations = [];
    var transactions = 0;
    foreach (var test in Case.All())
    {
        violations.AddRange(await checker.CheckAsync(test));
        transactions++;
    }

    int[][] orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
    foreach (var spelling in Case.Spellings)
    {
        foreach (var order in orders)
        {
            violations.AddRange(await checker.CheckCycleAsync(spelling, order));
            transactions++;
        }
    }

    Console.WriteLine($"{transactions} transactions: {checker.Accepted} accepted, {checker.PermittedRejections} refused where permitted.");
    List<Violation> existing = [];
    List<Violation> added = [];
    foreach (var violation in violations)
    {
        (known.Remove(violation.Key) ? existing : added).Add(violation);
    }

    Print("KNOWN", existing);
    Print("NEW", added);
    foreach (var absent in known)
    {
        Console.WriteLine($"GONE  {absent}: no longer happens");
    }

    Console.WriteLine(violations.Count == 0 ? "PASS" : $"FAIL: {violations.Count} violations");
    return violations.Count == 0 ? 0 : added.Count == 0 ? 1 : 3;
}
catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException or TaskCanceledException)
{
    await Console.Error.WriteLineAsync($"NO ANSWER: {exception.Message}");
    return 2;
}
finally
{
    server?.Dispose();
    SqlConnection.ClearAllPools();
    await ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
}

static void Print(string label, List<Violation> violations)
{
    foreach (var group in violations.GroupBy(violation => violation.Group))
    {
        Console.WriteLine($"{label,-5} {group.Key}: {group.Count()}");
        Console.WriteLine($"        {group.First().Case}");
        Console.WriteLine($"        {group.First().Detail}");
    }
}

// This verifier is the only writer in its throwaway database. Include history and tombstones, not search indexes.
async Task<string> ReadVersionsAsync()
{
    await using var sqlConnection = new SqlConnection(connection.ConnectionString);
    await sqlConnection.OpenAsync();
    await using var command = new SqlCommand("""
        SELECT ISNULL((SELECT ResourceTypeId, ResourceId, Version, ResourceSurrogateId, IsHistory, IsDeleted
                       FROM dbo.Resource ORDER BY ResourceTypeId, ResourceSurrogateId FOR JSON PATH), N'[]')
        """, sqlConnection);
    return (string)(await command.ExecuteScalarAsync())!;
}

async Task ExecuteAsync(string sql)
{
    await using var sqlConnection = new SqlConnection(master);
    await sqlConnection.OpenAsync();
    await using var command = new SqlCommand(sql, sqlConnection);
    await command.ExecuteNonQueryAsync();
}
