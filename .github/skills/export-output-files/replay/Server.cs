using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Ignixa.ExportOutputFilesReplay;

/// <summary>One shipped Ignixa.Web process on localhost, with SQL Server job state, as the Azure templates set, and Local blob storage.</summary>
internal sealed class Server : IDisposable
{
    private readonly Process _process;
    private readonly HttpClient _client;
    private readonly TextWriter _log;
    private bool _disposed;

    private Server(Process process, HttpClient client, TextWriter log)
    {
        _process = process;
        _client = client;
        _log = log;
    }

    internal static async Task<Server> StartAsync(string name, string webDirectory, string scratch, string connectionString)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        listener.Stop();

        var start = new ProcessStartInfo("dotnet", [Path.Combine(webDirectory, "Ignixa.Web.dll")])
        {
            WorkingDirectory = webDirectory, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var (key, value) in new Dictionary<string, string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Replay",
            ["ASPNETCORE_URLS"] = address,
            ["Tenants__Configurations__0__Packages__EnableAutoLoad"] = "false",
            ["Tenants__Configurations__1__Storage__ConnectionString"] = connectionString,
            ["SqlServer__AutomaticSchemaDeploymentEnabled"] = "true",
            ["BackgroundJobs__Repository"] = "SqlServer",
            ["BlobStorage__RootDirectory"] = Path.Combine(scratch, "blobs"),
            ["Experimental__Enabled"] = "false",
            ["Logging__LogLevel__Default"] = "Warning",
            ["Logging__LogLevel__Ignixa"] = "Information"
        })
        {
            start.Environment[key] = value;
        }

        var log = TextWriter.Synchronized(new StreamWriter(Path.Combine(scratch, $"{name}.log"), append: true) { AutoFlush = true });
        var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, line) => log.WriteLine(line.Data);
        process.ErrorDataReceived += (_, line) => log.WriteLine(line.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var server = new Server(process, new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromMinutes(3) }, log);
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            if (process.HasExited || deadline.Elapsed > TimeSpan.FromMinutes(4))
            {
                server.Dispose();
                throw new InvalidOperationException($"Server {name} did not start; see {name}.log.");
            }

            try
            {
                using var response = await server._client.GetAsync(new Uri("/tenant/1/Patient?_count=1", UriKind.Relative));
                if (response.IsSuccessStatusCode)
                {
                    return server;
                }
            }
            catch (HttpRequestException)
            {
                // Not listening yet.
            }

            await Task.Delay(500);
        }
    }

    internal async Task LoadPatientsAsync(IReadOnlyList<string> ids, int textLength)
    {
        var text = new string('x', textLength);
        foreach (var chunk in ids.Chunk(50))
        {
            using var response = await _client.PostAsJsonAsync(new Uri("/tenant/1", UriKind.Relative), new
            {
                resourceType = "Bundle",
                type = "batch",
                entry = chunk.Select(id => new
                {
                    resource = new
                    {
                        resourceType = "Patient", id,
                        text = new { status = "generated", div = $"<div xmlns=\"http://www.w3.org/1999/xhtml\">{text}</div>" }
                    },
                    request = new { method = "PUT", url = $"Patient/{id}" }
                })
            });
            var body = await response.Content.ReadAsStringAsync();
            var created = JsonNode.Parse(body)?["entry"]?.AsArray()
                .Count(entry => entry!["response"]!["status"]!.GetValue<string>().StartsWith("201", StringComparison.Ordinal));
            if (created != chunk.Length)
            {
                throw new InvalidOperationException($"Loading patients failed: {(int)response.StatusCode} {body[..Math.Min(body.Length, 500)]}");
            }
        }
    }

    internal async Task<string> StartExportAsync()
    {
        using var response = await _client.PostAsync(new Uri("/tenant/1/$export?_type=Patient", UriKind.Relative), null);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["jobId"]!.GetValue<string>();
    }

    /// <summary>Polls the public status endpoint. Returns the manifest, or null when the job did not complete.</summary>
    internal async Task<JsonNode?> WaitForManifestAsync(string jobId)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromMinutes(10))
        {
            using var response = await _client.GetAsync(new Uri($"/tenant/1/_export/{jobId}", UriKind.Relative));
            var body = await response.Content.ReadAsStringAsync();
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return JsonNode.Parse(body);
            }

            if (response.StatusCode != HttpStatusCode.Accepted)
            {
                Console.WriteLine($"   Job {jobId}: {(int)response.StatusCode} {body}");
                return null;
            }

            await Task.Delay(250);
        }

        throw new TimeoutException($"Export {jobId} did not end within 10 minutes.");
    }

    internal void Freeze() => ProcessSignal.Freeze(_process);

    internal void Resume() => ProcessSignal.Resume(_process);

    internal void Kill()
    {
        _process.Kill();
        _process.WaitForExit();
    }

    // Closes the log only after the output is drained. Windows does not let the next server open a log still open here.
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!_process.HasExited)
        {
            _process.Kill();
        }

        _process.WaitForExit();
        _process.Dispose();
        _client.Dispose();
        _log.Dispose();
    }
}
