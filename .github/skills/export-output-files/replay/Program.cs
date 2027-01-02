using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.ExportOutputFilesReplay;
using Microsoft.Data.SqlClient;

// Usage: <Ignixa.Web output directory> <scratch directory> <scenario>...
const int Patients = 600;
const int TextLength = 50_000;
var webDirectory = args[0];
var scratch = args[1];
var ids = Enumerable.Range(0, Patients).Select(index => $"export-{index:D4}").ToArray();
var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TEST_SQL_CONNECTION_STRING"));
var database = $"ExportReplay_{Guid.NewGuid():N}";
await ExecuteAsync(connection.ConnectionString, $"CREATE DATABASE [{database}]");
var master = connection.ConnectionString;
connection.InitialCatalog = database;
Server? first = null;
Server? second = null;
// A frozen server cannot react to Ctrl+C, so stop both here.
Console.CancelKeyPress += (_, _) =>
{
    first?.Dispose();
    second?.Dispose();
};
try
{
    first = await Server.StartAsync("first", webDirectory, scratch, connection.ConnectionString);
    await first.LoadPatientsAsync(ids, TextLength);
    Console.WriteLine($"Loaded {Patients} patients of about {TextLength / 1000} KB.");
    var correct = true;
    foreach (var scenario in args[2..])
    {
        Console.WriteLine($"{scenario}:");
        switch (scenario)
        {
            case "uninterrupted":
            {
                var job = await first.StartExportAsync();
                correct &= Report(scenario, await first.WaitForManifestAsync(job));
                break;
            }

            case "crash":
            {
                var job = await FreezeMidExportAsync(first, betweenAppends: false);
                first.Kill();
                Console.WriteLine("2. Killed the server and started it again.");
                first.Dispose();
                var elapsed = Stopwatch.StartNew();
                first = await Server.StartAsync("first", webDirectory, scratch, connection.ConnectionString);
                var manifest = await first.WaitForManifestAsync(job);
                Console.WriteLine($"3. The export ended {elapsed.Elapsed.TotalSeconds:F0} s after the restart began.");
                correct &= Report(scenario, manifest);
                break;
            }

            case "pause":
            {
                // A process frozen inside an append keeps the local file locked, which fails the job instead.
                var job = await FreezeMidExportAsync(first, betweenAppends: true);
                Console.WriteLine("2. Left that server frozen and started a second one on the same database and storage.");
                second = await Server.StartAsync("second", webDirectory, scratch, connection.ConnectionString);
                var manifest = await second.WaitForManifestAsync(job);
                correct &= Report("pause, when the job completed", manifest);
                var before = PublishedBytes(manifest);
                first.Resume();
                await Task.Delay(TimeSpan.FromSeconds(20));
                Console.WriteLine($"3. Resumed the first server. Published files: {before} bytes at completion, {PublishedBytes(manifest)} bytes 20 s later.");
                correct &= Report("pause, after the first server resumed", manifest);
                second.Dispose();
                second = null;
                break;
            }

            default:
                throw new ArgumentException($"Unknown scenario {scenario}.");
        }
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
    first?.Dispose();
    second?.Dispose();
    await ExecuteAsync(master, $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
}

// Freezes the server while a file already has data and its task still has no result. Starts another export if it missed.
async Task<string> FreezeMidExportAsync(Server server, bool betweenAppends)
{
    for (var attempt = 1; attempt <= 60; attempt++)
    {
        var job = await server.StartExportAsync();
        var directory = new DirectoryInfo(Path.Combine(scratch, "blobs", "partition", "1", "export", job));
        var deadline = Stopwatch.StartNew();
        while (!(directory.Exists && directory.EnumerateFiles().Any(file => file.Length > 0)))
        {
            directory.Refresh();
            if (deadline.Elapsed > TimeSpan.FromMinutes(1))
            {
                throw new TimeoutException($"Export {job} wrote no file within a minute.");
            }
        }

        server.Freeze();
        var open = await OpenTasksAsync(job);
        var partial = directory.EnumerateFiles()
            .Where(file => file.Length > 0 && open.Any(task => task.Contains(Partition(file), StringComparison.Ordinal))).ToArray();
        if (partial.Length > 0 && !(betweenAppends && directory.EnumerateFiles().Any(IsLocked)))
        {
            Console.WriteLine($"1. Froze the server on attempt {attempt}. Files with data whose task has no result yet:");
            foreach (var file in partial)
            {
                Console.WriteLine($"   {file.Name}: {file.Length} bytes");
            }

            return job;
        }

        server.Resume();
        await server.WaitForManifestAsync(job);
    }

    throw new InvalidOperationException("No export could be frozen between its first append and its result.");
}

async Task<IReadOnlyList<string>> OpenTasksAsync(string job)
{
    await using var sql = new SqlConnection(connection.ConnectionString);
    await sql.OpenAsync();
    await using var command = new SqlCommand(
        "SELECT P.[Text] FROM dt.NewTasks N WITH (NOLOCK) JOIN dt.Payloads P WITH (NOLOCK) " +
        "ON P.TaskHub = N.TaskHub AND P.InstanceID = N.InstanceID AND P.PayloadID = N.PayloadID WHERE N.InstanceID = @job", sql);
    command.Parameters.AddWithValue("@job", job);
    await using var reader = await command.ExecuteReaderAsync();
    var tasks = new List<string>();
    while (await reader.ReadAsync())
    {
        tasks.Add(reader.GetString(0));
    }

    return tasks;
}

// Compares the published manifest with the files a client would download from it.
bool Report(string scenario, JsonNode? manifest)
{
    if (manifest is null)
    {
        throw new InvalidOperationException($"{scenario}: the export did not complete, so there is no manifest to check.");
    }

    var seen = new Dictionary<string, int>();
    long promised = 0;
    long lines = 0;
    var malformed = 0;
    var wrongCounts = 0;
    var missingFiles = 0;
    foreach (var entry in manifest["output"]!.AsArray())
    {
        var count = entry!["count"]!.GetValue<long>();
        var path = new Uri(entry["url"]!.GetValue<string>()).LocalPath;
        promised += count;
        if (!File.Exists(path))
        {
            missingFiles++;
            continue;
        }

        long inFile = 0;
        foreach (var line in File.ReadLines(path))
        {
            inFile++;
            if (IdOf(line) is { } id)
            {
                seen[id] = seen.GetValueOrDefault(id) + 1;
            }
            else
            {
                malformed++;
            }
        }

        lines += inFile;
        wrongCounts += count == inFile ? 0 : 1;
    }

    var missing = ids.Count(id => !seen.ContainsKey(id));
    var repeated = seen.Count(pair => pair.Value > 1);
    var correct = missing == 0 && repeated == 0 && malformed == 0 && wrongCounts == 0 && missingFiles == 0 && seen.Count == ids.Length;
    Console.WriteLine($"{(correct ? "CORRECT" : "WRONG  ")} {scenario}: stored {ids.Length}, manifest counts {promised}, lines in files {lines}, " +
        $"missing {missing}, repeated {repeated}, malformed lines {malformed}, files whose count is wrong {wrongCounts}, " +
        $"missing files {missingFiles}");
    return correct;
}

// The Patient's id, or null for a line that is not a Patient with a string id.
static string? IdOf(string line)
{
    try
    {
        return JsonNode.Parse(line) is JsonObject resource
            && resource["resourceType"] is JsonValue type && type.TryGetValue(out string? typeName) && typeName == "Patient"
            && resource["id"] is JsonValue id && id.TryGetValue(out string? text) ? text : null;
    }
    catch (JsonException)
    {
        return null;
    }
}

// "Patient-1-9.ndjson" and "Patient-1-9-<suffix>.ndjson" both belong to the task whose path holds "Patient-1-9".
static string Partition(FileInfo file) =>
    string.Join('-', Path.GetFileNameWithoutExtension(file.Name).Split('-').Take(3));

static bool IsLocked(FileInfo file)
{
    try
    {
        using var stream = file.Open(FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        return false;
    }
    catch (IOException)
    {
        return true;
    }
}

// A missing file adds nothing here; Report counts it.
static long PublishedBytes(JsonNode? manifest) =>
    manifest!["output"]!.AsArray()
        .Select(entry => new FileInfo(new Uri(entry!["url"]!.GetValue<string>()).LocalPath))
        .Where(file => file.Exists)
        .Sum(file => file.Length);

static async Task ExecuteAsync(string connectionString, string sql)
{
    await using var connection = new SqlConnection(connectionString);
    await connection.OpenAsync();
#pragma warning disable CA2100 // The only variable part is a generated database name.
    await using var command = new SqlCommand(sql, connection) { CommandTimeout = 180 };
#pragma warning restore CA2100
    await command.ExecuteNonQueryAsync();
}
