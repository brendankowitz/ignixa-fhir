using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.ImportFileRedeliveryReplay;
using Microsoft.Data.SqlClient;

// Usage: <Ignixa.Web output directory> <scratch directory> <scenario>...
// Every odd line has no id. Every 100th line is an Observation, which the import must reject.
var webDirectory = args[0];
var scratch = args[1];
var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TEST_SQL_CONNECTION_STRING"));
var database = $"ImportReplay_{Guid.NewGuid():N}";
await ExecuteAsync(connection.ConnectionString, $"CREATE DATABASE [{database}]");
var master = connection.ConnectionString;
connection.InitialCatalog = database;
Server? server = null;
// On Windows the server has its own process group, which Ctrl+C does not reach.
Console.CancelKeyPress += (_, _) => server?.Dispose();
try
{
    server = await Server.StartAsync("server", webDirectory, scratch, connection.ConnectionString);
    var correct = true;
    foreach (var scenario in args[2..])
    {
        Console.WriteLine($"{scenario}:");
        // After SIGTERM the server exited in about 8 s, so that import has to take longer.
        var lines = scenario == "shutdown" ? 30_000 : 5_000;
        await using var inventory = new SqlConnection(connection.ConnectionString);
        await inventory.OpenAsync();
        var (name, job) = await StartAndFreezeMidImportAsync(server, scenario, lines, inventory);
        switch (scenario)
        {
            case "uninterrupted":
                server.Resume();
                break;

            case "crash":
                server.Kill();
                Console.WriteLine("2. Killed the server and started it again.");
                server.Dispose();
                server = await Server.StartAsync("server", webDirectory, scratch, connection.ConnectionString);
                break;

            case "shutdown":
                server.Resume();
                var stopping = Stopwatch.StartNew();
                server.Terminate();
                Console.WriteLine($"2. Asked the server to stop; it exited after {stopping.Elapsed.TotalSeconds:F0} s. Started it again.");
                server.Dispose();
                server = await Server.StartAsync("server", webDirectory, scratch, connection.ConnectionString);
                break;

            default:
                throw new ArgumentException($"Unknown scenario {scenario}.");
        }

        var elapsed = Stopwatch.StartNew();
        var updated = Line(name, 0);
        Console.WriteLine($"3. A client updated Patient/{updated}: {await server.SetGenderAsync(updated, "female")}.");
        if (!await IsTaskOpenAsync(name))
        {
            throw new InvalidOperationException("The import ended before the client update, so this run proves nothing.");
        }

        var result = await server.WaitForResultAsync(job);
        Console.WriteLine($"4. The import completed {elapsed.Elapsed.TotalSeconds:F0} s later.");
        correct &= await ReportAsync(server, scenario, name, lines, updated, result, StoredResourcesAsync(inventory));
    }

    return correct ? 0 : 1;
}
catch (Exception exception) when (exception is InvalidOperationException or TimeoutException or HttpRequestException or SqlException or ArgumentException)
{
    Console.WriteLine($"NO ANSWER: {exception.Message}");
    return 2;
}
finally
{
    server?.Dispose();
    await ExecuteAsync(master, $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
}

// Leaves the server frozen with some lines stored and no result for the file. Imports another file if it missed.
async Task<(string Name, string Job)> StartAndFreezeMidImportAsync(Server running, string scenario, int lines, SqlConnection inventory)
{
    var directory = Directory.CreateDirectory(Path.Combine(scratch, "blobs", "import"));
    for (var attempt = 1; attempt <= 20; attempt++)
    {
        var name = $"{scenario}{attempt}";
        await File.WriteAllLinesAsync(Path.Combine(directory.FullName, $"{name}.ndjson"), Enumerable.Range(0, lines).Select(index => Json(name, index)));
        // Earlier scenarios and missed freezes share the database. Exclude their rows, not patients missing an index.
        await using var snapshot = new SqlCommand("""
            DROP TABLE IF EXISTS #BeforeImport;
            SELECT ResourceTypeId, ResourceSurrogateId INTO #BeforeImport FROM dbo.Resource WHERE IsHistory = 0;
            """, inventory);
        await snapshot.ExecuteNonQueryAsync();
        var job = await running.StartImportAsync($"import/{name}.ndjson");
        var deadline = Stopwatch.StartNew();
        while (await StoredWithIdAsync(name) == 0)
        {
            if (deadline.Elapsed > TimeSpan.FromMinutes(1))
            {
                throw new TimeoutException($"Import {job} stored nothing within a minute.");
            }
        }

        running.Freeze();
        if (await IsTaskOpenAsync(name))
        {
            Console.WriteLine($"1. Froze the server on attempt {attempt}: {await StoredWithIdAsync(name)} of {lines / 2} lines with an id stored, no result for the file yet.");
            return (name, job);
        }

        running.Resume();
        await running.WaitForResultAsync(job);
    }

    throw new InvalidOperationException("No import could be frozen between its first batch and its result.");
}

static async IAsyncEnumerable<(string Type, string Id, int Version, JsonObject Body)> StoredResourcesAsync(SqlConnection inventory)
{
    await using var command = new SqlCommand("""
        SELECT t.Name, r.ResourceId, r.Version, DECOMPRESS(r.RawResource)
        FROM dbo.Resource r JOIN dbo.ResourceType t ON r.ResourceTypeId = t.ResourceTypeId
        WHERE r.IsHistory = 0 AND r.IsDeleted = 0
          AND NOT EXISTS (SELECT 1 FROM #BeforeImport b WHERE b.ResourceTypeId = r.ResourceTypeId
                          AND b.ResourceSurrogateId = r.ResourceSurrogateId)
        """, inventory);
    await using var reader = await command.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
        var resource = JsonNode.Parse(await reader.GetFieldValueAsync<byte[]>(3))!.AsObject();
        yield return (reader.GetString(0), reader.GetString(1), reader.GetInt32(2), resource);
    }
}

static bool MatchesInput(JsonObject body, string name, int index, string id, bool updated)
{
    var expected = JsonNode.Parse(Json(name, index))!.AsObject();
    expected["id"] ??= id;
    if (updated)
    {
        expected["gender"] = "female";
    }

    // The input has no meta. Storage stamps it, and the skip-written-lines probe adds meta.source.
    body.Remove("meta");
    return (string?)expected["id"] == id && JsonNode.DeepEquals(expected, body);
}

static async Task<bool> ReportAsync(Server running, string scenario, string name, int lines, string updated, JsonNode result,
    IAsyncEnumerable<(string Type, string Id, int Version, JsonObject Body)> resources)
{
    var accepted = Enumerable.Range(0, lines).Where(index => !IsRejected(index)).ToDictionary(index => Line(name, index));
    List<string> stored = [];
    Dictionary<string, int> perLine = [];
    var (otherResources, extraVersions, changed) = (0, 0, 0);
    await foreach (var (type, id, version, body) in resources)
    {
        if (type != "Patient")
        {
            otherResources++;
            continue;
        }

        stored.Add(id);
        var identifier = body["identifier"]?.AsArray().FirstOrDefault(item => (string?)item?["system"] == "urn:ignixa:replay:line");
        var line = (string?)identifier?["value"] ?? string.Empty;
        perLine[line] = perLine.GetValueOrDefault(line) + 1;
        if (accepted.TryGetValue(line, out int index) && !MatchesInput(body, name, index, id, id == updated))
        {
            changed++;
        }

        if (version != (id == updated ? 2 : 1))
        {
            extraVersions++;
        }
    }

    var indexed = await running.SearchPatientsAsync(name);
    var indexMatches = indexed.Select(patient => (string)patient["id"]!).Order(StringComparer.Ordinal)
        .SequenceEqual(stored.Order(StringComparer.Ordinal));
    var count = result["output"]![0]!["count"]!.GetValue<int>();
    var rejected = result["error"]!.AsArray().Sum(entry => entry!["count"]!.GetValue<int>());
    var missing = accepted.Keys.Count(line => !perLine.ContainsKey(line));
    var unexpected = otherResources + perLine.Keys.Count(line => !accepted.ContainsKey(line));
    var duplicated = perLine.Count(pair => pair.Value > 1);
    var final = await running.ReadPatientIfStoredAsync(updated);
    var kept = final?["gender"]?.GetValue<string>() == "female";
    var update = final is null ? "LOST (patient gone)" : kept ? "kept" : $"LOST (now version {Server.Version(final)})";
    var wrongCounts = count != accepted.Count || rejected != lines - accepted.Count;
    var correct = missing == 0 && unexpected == 0 && duplicated == 0 && extraVersions == 0 && changed == 0 && kept && !wrongCounts && indexMatches;
    Console.WriteLine($"{(correct ? "CORRECT" : "WRONG  ")} {scenario}: accepted lines {accepted.Count}, reported count {count}, patients stored {stored.Count}, " +
        $"missing {missing}, unexpected {unexpected}, lines stored twice or more {duplicated}, resources with an extra version {extraVersions}, " +
        $"client update {update}, rejected {rejected} of {lines - accepted.Count}, non-Patients stored {otherResources}, " +
        $"changed bodies {changed}, family search matches storage {indexMatches}");
    return correct;
}

async Task<int> StoredWithIdAsync(string name) => (int)(await ScalarAsync(
    "SELECT COUNT(*) FROM dbo.Resource WITH (NOLOCK) WHERE IsHistory = 0 AND ResourceId LIKE @text", $"{name}-%"))!;

async Task<bool> IsTaskOpenAsync(string name) => (int)(await ScalarAsync(
    "SELECT COUNT(*) FROM dt.NewTasks N WITH (NOLOCK) JOIN dt.Payloads P WITH (NOLOCK) " +
    "ON P.TaskHub = N.TaskHub AND P.InstanceID = N.InstanceID AND P.PayloadID = N.PayloadID " +
    "WHERE N.Name LIKE '%StreamingImportFileActivity' AND P.[Text] LIKE @text", $"%/{name}.ndjson%"))! > 0;

async Task<object?> ScalarAsync(string sql, string text)
{
    await using var open = new SqlConnection(connection.ConnectionString);
    await open.OpenAsync();
#pragma warning disable CA2100 // Both callers pass constant SQL.
    await using var command = new SqlCommand(sql, open);
#pragma warning restore CA2100
    command.Parameters.AddWithValue("@text", text);
    return await command.ExecuteScalarAsync();
}

static bool IsRejected(int index) => index % 100 == 50;

static string Line(string name, int index) => string.Create(CultureInfo.InvariantCulture, $"{name}-{index:D5}");

static string Json(string name, int index) => JsonSerializer.Serialize(new Dictionary<string, object>
{
    ["resourceType"] = IsRejected(index) ? "Observation" : "Patient",
    [index % 2 == 0 ? "id" : "language"] = index % 2 == 0 ? Line(name, index) : "en",
    ["identifier"] = new[] { new { system = "urn:ignixa:replay:line", value = Line(name, index) } },
    ["name"] = new[] { new { family = name } }
});

static async Task ExecuteAsync(string connectionString, string sql)
{
    await using var connection = new SqlConnection(connectionString);
    await connection.OpenAsync();
#pragma warning disable CA2100 // The only variable part is a generated database name.
    await using var command = new SqlCommand(sql, connection) { CommandTimeout = 180 };
#pragma warning restore CA2100
    await command.ExecuteNonQueryAsync();
}
