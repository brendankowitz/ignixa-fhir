using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Ignixa.Application.BackgroundOperations.Reindex;
using Ignixa.Application.Features.Conformance;
using Ignixa.Conformance.Events.Models;
using Ignixa.DataLayer.SqlServer;
using Ignixa.Domain.Abstractions;
using Ignixa.Domain.Models;
using Ignixa.PackageManagement.Abstractions;
using Ignixa.PackageManagement.Models;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit.Abstractions;

namespace Ignixa.SearchParameterReindexCutoffReplay;

/// <summary>
/// Replays the model's counterexample against the real server. Both facts assert the intended property, and only it is
/// a Shouldly assertion. A failed setup step throws, which the replay script reports as no answer.
/// </summary>
public sealed class LateMergeReplay(ITestOutputHelper output)
{
    private const int TenantId = 1;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(90);

    // Control: the same held writer, released before the activation, so its row is there to be reindexed.
    [Fact]
    public Task GivenASlowWrite_WhenItMergesBeforeTheWatcherActs_ThenAnEnabledParameterFindsIt() => ReplayAsync(late: false);

    [Fact]
    public Task GivenASlowWrite_WhenItMergesAfterTheWatcherCompletedIt_ThenAnEnabledParameterFindsIt() => ReplayAsync(late: true);

    private async Task ReplayAsync(bool late)
    {
        await using var fixture = new ReplayFixture();
        await fixture.InitializeAsync();
        var marker = Guid.NewGuid().ToString("N");
        var code = $"cutoff-{marker}";
        var canonical = $"http://example.org/SearchParameter/{code}";
        var existing = $"existing-{marker}";
        var slow = $"slow-{marker}";
        await StoreParameterAsync(fixture.Services, code, canonical);
        await RequireCreatedAsync(PutAsync(fixture.Client, existing, marker), existing);

        fixture.Gate.Arm();
        var slowWrite = PutAsync(fixture.Client, slow, marker);
        var transactionId = await fixture.Gate.Held.WaitAsync(Limit);
        output.WriteLine($"1. PUT Patient/{slow} allocated transaction {transactionId} and has not merged.");
        if (!late)
        {
            fixture.Gate.Release();
            await RequireCreatedAsync(slowWrite, slow);
        }

        var activation = await fixture.Services.GetRequiredService<PackageActivationPipeline>()
            .ActivateAsync(code, "1.0.0", CancellationToken.None);
        Require(activation.Success, $"Activating {code} failed: {string.Join("; ", activation.Issues)}");
        var jobId = activation.ReindexJobId ?? throw new InvalidOperationException($"Activating {code} started no reindex job.");
        var jobs = fixture.Services.GetRequiredService<IBackgroundJobRepository<ReindexJobDefinition>>();
        BackgroundJob<ReindexJobDefinition>? job = null;
        await WaitAsync(() => $"the job to end; it is {job?.Status}: {job?.ErrorMessage} {job?.Progress}", async () =>
        {
            job = (await jobs.ListAsync((int)BackgroundJobType.Reindex, CancellationToken.None)).Single(candidate => candidate.JobId == jobId);
            return job?.Status is "Completed" or "Failed" or "Cancelled";
        });
        Require(job!.Status == "Completed", $"Reindex job {jobId} ended {job.Status}: {job.ErrorMessage}");
        var parameter = fixture.Services.GetRequiredService<ConformanceState>().FindByCanonical(canonical)!;
        Require(parameter.Status == SearchParameterStatus.Enabled, $"The parameter is {parameter.Status}, so no Enabled parameter can miss a write.");
        output.WriteLine($"2. Reindex job {jobId}: {job.Status}. Parameter: {parameter.Status}.");
        var completed = await ScalarAsync(fixture, "SELECT CAST(IsCompleted AS int) FROM dbo.Transactions WHERE SurrogateIdRangeFirstValue = @Value", transactionId);
        output.WriteLine($"3. Transaction {transactionId} IsCompleted, before release: {completed}.");
        Require(!late || completed == 1, "The held transaction is not completed, so the writer would not merge after the watcher completed it.");

        fixture.Gate.Release();
        await RequireCreatedAsync(slowWrite, slow);
        output.WriteLine($"4. PUT Patient/{slow}: 201.");
        using (var read = await fixture.Client.GetAsync(new Uri($"/tenant/1/Patient/{slow}", UriKind.Relative)))
        {
            Require(read.StatusCode == HttpStatusCode.OK, $"GET Patient/{slow} returned {(int)read.StatusCode}.");
        }

        output.WriteLine($"5. Rows indexed for the new parameter on the slow resource: {await ScalarAsync(fixture, "SELECT COUNT(*) FROM dbo.TokenSearchParam t JOIN dbo.SearchParam p ON p.SearchParamId = t.SearchParamId WHERE p.Uri LIKE '%cutoff-%' AND t.ResourceSurrogateId = @Value", transactionId)}.");

        IReadOnlyList<string> found = [];
        await WaitAsync(() => "the parameter to be searchable", async () =>
        {
            using var response = await SearchAsync(fixture.Client, code, marker);
            var body = await response.Content.ReadAsStringAsync();
            found = response.IsSuccessStatusCode ? Ids(body) : [];
            return response.IsSuccessStatusCode;
        });
        var builtIn = await SearchBuiltInAsync(fixture.Client, marker);
        output.WriteLine($"6. Patient?{code}= : {string.Join(", ", found)}");
        output.WriteLine($"7. Patient?identifier= : {string.Join(", ", builtIn)}");

        Require(
            builtIn.Count == 2 && builtIn.Contains(existing) && builtIn.Contains(slow),
            $"Patient?identifier= found [{string.Join(", ", builtIn)}], so a write is missing, not only its index.");
        found.ShouldBe([existing, slow], ignoreOrder: true);
    }

    private static void Require(bool condition, string failure)
    {
        if (!condition)
        {
            throw new InvalidOperationException(failure);
        }
    }

    private static async Task RequireCreatedAsync(Task<HttpStatusCode> put, string id)
    {
        var status = await put;
        Require(status == HttpStatusCode.Created, $"PUT Patient/{id} returned {(int)status}.");
    }

    private static async Task<HttpStatusCode> PutAsync(HttpClient client, string id, string marker)
    {
        using var response = await client.PutAsJsonAsync(
            $"/tenant/1/Patient/{id}",
            new { resourceType = "Patient", id, identifier = new[] { new { system = "urn:cutoff", value = marker } } });
        return response.StatusCode;
    }

    private static async Task<HttpResponseMessage> SearchAsync(HttpClient client, string code, string marker)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/tenant/1/Patient?{code}={Uri.EscapeDataString($"urn:cutoff|{marker}")}");
        request.Headers.Add("Prefer", "handling=strict");
        return await client.SendAsync(request);
    }

    private static async Task<IReadOnlyList<string>> SearchBuiltInAsync(HttpClient client, string marker)
    {
        using var response = await SearchAsync(client, "identifier", marker);
        return Ids(await response.EnsureSuccessStatusCode().Content.ReadAsStringAsync());
    }

    private static string[] Ids(string bundle) =>
        JsonNode.Parse(bundle)!["entry"]?.AsArray().Select(entry => entry!["resource"]!["id"]!.GetValue<string>()).ToArray() ?? [];

    private static async Task<int> ScalarAsync(ReplayFixture fixture, string sql, long value)
    {
#pragma warning disable CA2100 // Literal queries from this file.
        using var command = new SqlCommand(sql);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("@Value", value);
        return (await fixture.Services.GetRequiredService<ISqlExecutionService>()
            .ExecuteReaderAsync(TenantId, command, reader => reader.GetInt32(0), CancellationToken.None)).Single();
    }

    private static async Task WaitAsync(Func<string> what, Func<Task<bool>> condition)
    {
        var expires = DateTimeOffset.UtcNow + Limit;
        while (!await condition())
        {
            if (DateTimeOffset.UtcNow > expires)
            {
                throw new TimeoutException($"Timed out waiting for {what()}.");
            }

            await Task.Delay(100);
        }
    }

    private static async Task StoreParameterAsync(IServiceProvider services, string code, string canonical) =>
        await services.GetRequiredService<IPackageResourceRepository>().UpsertAsync(
            new PackageResource
            {
                PackageId = code,
                PackageVersion = "1.0.0",
                ResourceType = "SearchParameter",
                ResourceId = code,
                Canonical = canonical,
                Version = "1.0.0",
                FhirVersion = "4.0.1",
                ResourceJson = new JsonObject
                {
                    ["resourceType"] = "SearchParameter", ["id"] = code, ["url"] = canonical, ["version"] = "1.0.0",
                    ["name"] = "ReindexCutoff", ["status"] = "active", ["code"] = code, ["base"] = new JsonArray("Patient"),
                    ["type"] = "token", ["expression"] = "Patient.identifier",
                }.ToJsonString(),
            },
            CancellationToken.None);
}
