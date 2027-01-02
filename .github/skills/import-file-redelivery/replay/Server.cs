using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ignixa.ImportFileRedeliveryReplay;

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
        if (OperatingSystem.IsWindows())
        {
            start.CreateNewProcessGroup = true;
        }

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

    internal async Task<string> StartImportAsync(string file)
    {
        using var response = await _client.PostAsync(new Uri("/tenant/1/$import", UriKind.Relative), Fhir(new
        {
            resourceType = "Parameters",
            parameter = new object[]
            {
                new { name = "inputFormat", valueCode = "application/fhir+ndjson" },
                new
                {
                    name = "input",
                    part = new object[] { new { name = "type", valueCode = "Patient" }, new { name = "url", valueUri = file } }
                }
            }
        }));
        var body = await response.Content.ReadAsStringAsync();
        return response.StatusCode == HttpStatusCode.Accepted
            ? JsonNode.Parse(body)!["jobId"]!.GetValue<string>()
            : throw new InvalidOperationException($"$import was refused: {(int)response.StatusCode} {body}");
    }

    /// <summary>Polls the public status endpoint until the job completes, and returns its result.</summary>
    internal async Task<JsonNode> WaitForResultAsync(string jobId)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromMinutes(10))
        {
            using var response = await _client.GetAsync(new Uri($"/tenant/1/_import/{jobId}", UriKind.Relative));
            var body = await response.Content.ReadAsStringAsync();
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return JsonNode.Parse(body)!;
            }

            if (response.StatusCode != HttpStatusCode.Accepted)
            {
                throw new InvalidOperationException($"Import {jobId} did not complete: {(int)response.StatusCode} {body}");
            }

            await Task.Delay(250);
        }

        throw new TimeoutException($"Import {jobId} did not end within 10 minutes.");
    }

    internal async Task<JsonNode> ReadPatientAsync(string id) =>
        await ReadPatientIfStoredAsync(id) ?? throw new InvalidOperationException($"Patient/{id} does not exist.");

    /// <summary>Null when the server says the patient does not exist; any other failure to read it is no answer.</summary>
    internal async Task<JsonNode?> ReadPatientIfStoredAsync(string id)
    {
        using var response = await _client.GetAsync(new Uri($"/tenant/1/Patient/{id}", UriKind.Relative));
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return null;
        }

        if (response.StatusCode != HttpStatusCode.OK || JsonNode.Parse(await response.Content.ReadAsStringAsync()) is not JsonObject patient)
        {
            throw new InvalidOperationException($"GET Patient/{id} returned {(int)response.StatusCode} without a readable patient.");
        }

        return patient;
    }

    /// <summary>
    /// Reads a patient that still has only its imported version, sets its gender, and writes it back on condition that
    /// nobody changed it in between.
    /// </summary>
    internal async Task<string> SetGenderAsync(string id, string gender)
    {
        var patient = await ReadPatientAsync(id);
        var readVersion = Version(patient);
        if (readVersion != "1")
        {
            throw new InvalidOperationException($"Patient/{id} was at version {readVersion} before the client update, so its line was already written twice.");
        }

        patient["gender"] = gender;
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri($"/tenant/1/Patient/{id}", UriKind.Relative)) { Content = Fhir(patient) };
        request.Headers.TryAddWithoutValidation("If-Match", $"W/\"{readVersion}\"");
        using var response = await _client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var stored = await ReadPatientAsync(id);
        return stored["gender"]?.GetValue<string>() == gender
            ? $"read version {readVersion}, PUT returned {(int)response.StatusCode}, now version {Version(stored)}"
            : throw new InvalidOperationException($"Patient/{id} did not keep the update even before the import went on.");
    }

    /// <summary>Follows every page of a search for one family name.</summary>
    internal async Task<IReadOnlyList<JsonNode>> SearchPatientsAsync(string family)
    {
        var patients = new List<JsonNode>();
        var next = $"/tenant/1/Patient?family:exact={family}&_count=500";
        while (next is not null)
        {
            using var response = await _client.GetAsync(new Uri(next, UriKind.RelativeOrAbsolute));
            response.EnsureSuccessStatusCode();
            var bundle = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            patients.AddRange((bundle["entry"]?.AsArray() ?? []).Select(entry => entry!["resource"]!));
            next = bundle["link"]?.AsArray().FirstOrDefault(link => link!["relation"]!.GetValue<string>() == "next")?["url"]!.GetValue<string>();
        }

        return patients;
    }

    internal static string Version(JsonNode resource) => resource["meta"]!["versionId"]!.GetValue<string>();

    /// <summary>Asks the server to stop, as a deployment or a scale-in does, and waits for it to exit.</summary>
    internal void Terminate()
    {
        ProcessSignal.Terminate(_process);
        if (!_process.WaitForExit(TimeSpan.FromMinutes(3)))
        {
            throw new TimeoutException("The server did not exit within 3 minutes of being asked to stop.");
        }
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

    private static StringContent Fhir(object content) =>
        new(JsonSerializer.Serialize(content), Encoding.UTF8, "application/fhir+json");
}
