using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Ignixa.TransactionFullUrlReferencesVerifier;

/// <summary>One shipped Ignixa.Web process on localhost, with its shipped R4 tenant 1 on SQL Server.</summary>
internal sealed class Server : IDisposable
{
    private readonly Process _process;
    private readonly HttpClient _client;

    private Server(Process process, HttpClient client)
    {
        _process = process;
        _client = client;
    }

    internal string Base => $"{_client.BaseAddress}tenant/1/";

    internal static async Task<Server> StartAsync(string webDirectory, string scratch, string connectionString)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        listener.Stop();

        var start = new ProcessStartInfo("dotnet", [Path.Combine(webDirectory, "Ignixa.Web.dll")])
        {
            WorkingDirectory = webDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var (key, value) in new Dictionary<string, string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Replay",
            ["ASPNETCORE_URLS"] = address,
            ["Tenants__Configurations__0__Packages__EnableAutoLoad"] = "false",
            ["Tenants__Configurations__1__Storage__ConnectionString"] = connectionString,
            ["SqlServer__AutomaticSchemaDeploymentEnabled"] = "true",
            ["BlobStorage__RootDirectory"] = Path.Combine(scratch, "blobs"),
            ["Experimental__Enabled"] = "false",
            ["Logging__LogLevel__Default"] = "Warning",
            ["Logging__LogLevel__Ignixa"] = "Warning"
        })
        {
            start.Environment[key] = value;
        }

        var log = TextWriter.Synchronized(new StreamWriter(Path.Combine(scratch, "server.log")) { AutoFlush = true });
        var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, line) => log.WriteLine(line.Data);
        process.ErrorDataReceived += (_, line) => log.WriteLine(line.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var server = new Server(process, new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromMinutes(1) });
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            if (process.HasExited || elapsed.Elapsed > TimeSpan.FromMinutes(4))
            {
                server.Dispose();
                throw new InvalidOperationException("The server did not start; see server.log.");
            }

            try
            {
                if ((await server.SendAsync(HttpMethod.Get, "Patient?_count=1")).Status == 200)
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

    internal async Task<(int Status, JsonNode? Body)> SendAsync(HttpMethod method, string relativeUrl, JsonNode? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri((Base + relativeUrl).TrimEnd('/')));
        if (body != null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/fhir+json");
        }

        using var response = await _client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    public void Dispose()
    {
        if (!_process.HasExited)
        {
            _process.Kill();
            _process.WaitForExit();
        }

        _process.Dispose();
        _client.Dispose();
    }
}
