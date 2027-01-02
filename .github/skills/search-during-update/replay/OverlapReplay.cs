using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit.Abstractions;

namespace Ignixa.SearchDuringUpdateReplay;

/// <summary>
/// Every fact asserts the intended property: a search returns a resource exactly once when every committed version of
/// it matches. The updates change only birthDate, so each version matches the family name and identifier searched for.
/// rowVersioning false is the isolation a SQL Server database has by default; true sets READ_COMMITTED_SNAPSHOT.
/// Only that property is a Shouldly assertion. A failed setup step throws, which the replay script reports as no answer.
/// </summary>
public sealed class OverlapReplay(Servers servers, ITestOutputHelper output) : IClassFixture<Servers>
{
    private const string OneCriterion = "identifier=urn:race|{0}";
    private const string TwoCriteria = "family={0}&identifier=urn:race|{0}";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TrafficTime = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(OneCriterion, false)]
    [InlineData(TwoCriteria, false)]
    [InlineData(OneCriterion, true)]
    [InlineData(TwoCriteria, true)]
    public async Task GivenASearchStartedMidUpdate_WhenTheUpdateCommits_ThenThePatientIsReturnedOnce(string query, bool rowVersioning)
    {
        var fixture = await StartAsync(rowVersioning);
        var id = Marker();
        var search = Criteria(query, id);
        await PutAsync(fixture.Client, id, 1, HttpStatusCode.Created);
        Require((await SearchAsync(fixture.Client, search)).SequenceEqual([$"{id}/1"]), "The search before the update did not return version 1 once.");

        var found = await DuringUpdateAsync(fixture, id, () => SearchAsync(fixture.Client, search));

        output.WriteLine($"4. That search returned [{string.Join(", ", found)}].");
        Require((await SearchAsync(fixture.Client, search)).SequenceEqual([$"{id}/2"]), "The search after the update did not return version 2 once.");
        output.WriteLine($"5. The same search afterwards returned [{id}/2].");
        found.Select(IdOf).ShouldBe([id]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAConditionalUpdateStartedMidUpdate_WhenTheUpdateCommits_ThenNoSecondPatientIsCreated(bool rowVersioning)
    {
        var fixture = await StartAsync(rowVersioning);
        var id = Marker();
        await PutAsync(fixture.Client, id, 1, HttpStatusCode.Created);

        var status = await DuringUpdateAsync(fixture, id, () => ConditionalPutAsync(fixture.Client, id));

        var stored = await CurrentWithIdentifierAsync(fixture, id);
        output.WriteLine($"4. PUT Patient?{Criteria(TwoCriteria, id)} returned {(int)status}.");
        output.WriteLine($"5. Current patients with that identifier: {string.Join(", ", stored)}.");
        status.ShouldNotBe(HttpStatusCode.Created);
        stored.ShouldBe([id]);
    }

    /// <summary>Ordinary traffic with nothing held: one client updates a patient while eight search for it.</summary>
    [Theory]
    [InlineData(OneCriterion, false)]
    [InlineData(TwoCriteria, false)]
    [InlineData(TwoCriteria, true)]
    public async Task GivenOrdinaryTraffic_WhenAPatientIsUpdatedRepeatedly_ThenEverySearchReturnsItOnce(string query, bool rowVersioning)
    {
        var fixture = await StartAsync(rowVersioning);
        var id = Marker();
        var search = Criteria(query, id);
        await PutAsync(fixture.Client, id, 1, HttpStatusCode.Created);
        using var stop = new CancellationTokenSource(TrafficTime);
        var results = new ConcurrentBag<string[]>();
        var (updates, rejected) = (0, 0);
        var searches = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                results.Add([.. (await SearchAsync(fixture.Client, search)).Select(IdOf)]);
            }
        })).ToArray();
        while (!stop.IsCancellationRequested)
        {
            // SKILL.md, "Also seen": an update can be refused when the surrogate id sequence wraps. It changes nothing.
            using var response = await fixture.Client.PutAsJsonAsync($"/tenant/1/Patient/{id}", Patient(id, id, updates + 2));
            await RequireAsync(response, HttpStatusCode.OK, HttpStatusCode.PreconditionFailed);
            updates += response.StatusCode == HttpStatusCode.OK ? 1 : 0;
            rejected += response.StatusCode == HttpStatusCode.OK ? 0 : 1;
        }

        await Task.WhenAll(searches);
        output.WriteLine($"{results.Count} searches during {updates} updates ({rejected} more refused with 412): " +
            $"{results.Count(found => found.Length == 0)} returned nothing, {results.Count(found => found.Count(x => x == id) > 1)} returned it twice, " +
            $"{results.Count(found => found.Any(x => x != id))} returned another patient.");
        Require(!results.IsEmpty && updates > 0, "No search or no update completed, so nothing overlapped.");
        results.Select(found => string.Join(", ", found)).ShouldAllBe(found => found == id);
    }

    /// <summary>Ordinary traffic with nothing held: each patient gets one update and one conditional update at once.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenOrdinaryTraffic_WhenUpdatesAndConditionalUpdatesOverlap_ThenNoSecondPatientIsCreated(bool rowVersioning)
    {
        var fixture = await StartAsync(rowVersioning);
        var (pairs, duplicated, missing) = (0, 0, 0);
        for (var elapsed = Stopwatch.StartNew(); elapsed.Elapsed < TrafficTime; pairs++)
        {
            var id = Marker();
            await PutAsync(fixture.Client, id, 1, HttpStatusCode.Created);
            var conditional = ConditionalPutAsync(fixture.Client, id);
            var plain = fixture.Client.PutAsJsonAsync($"/tenant/1/Patient/{id}", Patient(id, id, 2));
            await Task.WhenAll(conditional, plain);
            using var response = await plain;
            await RequireAsync(response, HttpStatusCode.OK, HttpStatusCode.PreconditionFailed);
            var stored = await CurrentWithIdentifierAsync(fixture, id);
            if (await conditional == HttpStatusCode.Created || stored.Count > 1)
            {
                duplicated++;
            }

            if (!stored.Contains(id))
            {
                missing++;
            }
        }

        output.WriteLine($"{pairs} overlapping pairs: {duplicated} returned 201 or left two current patients with one identifier, {missing} lost the original.");
        duplicated.ShouldBe(0);
        missing.ShouldBe(0);
    }

    private async Task<ReplayFixture> StartAsync(bool rowVersioning)
    {
        var fixture = await servers.GetAsync(rowVersioning);
        var actual = (await fixture.QueryAsync("SELECT CAST(is_read_committed_snapshot_on AS int) FROM sys.databases WHERE database_id = DB_ID()")).Single();
        Require(actual == (rowVersioning ? "1" : "0"), $"is_read_committed_snapshot_on is {actual}, not {rowVersioning}.");
        output.WriteLine($"0. READ_COMMITTED_SNAPSHOT is {(rowVersioning ? "ON" : "OFF")}.");
        return fixture;
    }

    /// <summary>Starts <paramref name="read"/> while the update of <paramref name="id"/> is inside MergeResources, then lets it commit.</summary>
    private async Task<T> DuringUpdateAsync<T>(ReplayFixture fixture, string id, Func<Task<T>> read)
    {
        await using var hold = await RowHold.TakeAsync(fixture, id);
        var update = PutAsync(fixture.Client, id, 2, HttpStatusCode.OK);
        var writer = await BlockedAsync(fixture, hold.SessionId, update);
        output.WriteLine($"1. PUT Patient/{id} is inside MergeResources, waiting for {writer!.Value.Resource}.");

        var reading = read();
        var reader = await BlockedAsync(fixture, writer.Value.SessionId, reading);
        output.WriteLine(reader is null
            ? "2. The search ran to its end without waiting for the update."
            : $"2. The search is waiting for the update at {reader.Value.Resource}.");
        await hold.ReleaseAsync();
        await update;
        output.WriteLine("3. The update committed: 200.");
        return await reading.WaitAsync(Limit);
    }

    /// <summary>Waits until a session is blocked by <paramref name="blocker"/>; null if <paramref name="operation"/> ends first.</summary>
    private static async Task<(short SessionId, string Resource)?> BlockedAsync(ReplayFixture fixture, int blocker, Task operation)
    {
        for (var elapsed = Stopwatch.StartNew(); elapsed.Elapsed < Limit; await Task.Delay(20))
        {
            if (await RowHold.BlockedByAsync(fixture, blocker) is { } blocked)
            {
                return blocked;
            }

            if (operation.IsCompleted)
            {
                await operation;
                return null;
            }
        }

        throw new TimeoutException($"Nothing was blocked by session {blocker}.");
    }

    private static string Marker() => $"p{Guid.NewGuid():N}";

    private static string Criteria(string query, string id) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, query, id);

    private static string IdOf(string idAndVersion) => idAndVersion.Split('/')[0];

    private static JsonObject Patient(string? id, string identifier, int revision)
    {
        var patient = new JsonObject
        {
            ["resourceType"] = "Patient",
            ["identifier"] = new JsonArray(new JsonObject { ["system"] = "urn:race", ["value"] = identifier }),
            ["name"] = new JsonArray(new JsonObject { ["family"] = identifier }),
            ["gender"] = "female",
            ["birthDate"] = new DateOnly(1970, 1, 1).AddDays(revision).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        };
        if (id is not null)
        {
            patient["id"] = id;
        }

        return patient;
    }

    private static async Task PutAsync(HttpClient client, string id, int revision, HttpStatusCode expected)
    {
        using var response = await client.PutAsJsonAsync($"/tenant/1/Patient/{id}", Patient(id, id, revision));
        await RequireAsync(response, expected);
    }

    // 200 updates the patient, 201 creates another, and 412 refuses.
    private static async Task<HttpStatusCode> ConditionalPutAsync(HttpClient client, string identifier)
    {
        using var response = await client.PutAsJsonAsync(
            $"/tenant/1/Patient?{Criteria(TwoCriteria, identifier)}".Replace("|", "%7C", StringComparison.Ordinal), Patient(null, identifier, 3));
        await RequireAsync(response, HttpStatusCode.OK, HttpStatusCode.Created, HttpStatusCode.PreconditionFailed);
        return response.StatusCode;
    }

    // Any other status means the server failed, which says nothing about the property: no answer rather than a failed assertion.
    private static async Task RequireAsync(HttpResponseMessage response, params HttpStatusCode[] expected)
    {
        if (!expected.Contains(response.StatusCode))
        {
            throw new InvalidOperationException(
                $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri} returned {(int)response.StatusCode}: " +
                await response.Content.ReadAsStringAsync());
        }
    }

    private static void Require(bool condition, string failure)
    {
        if (!condition)
        {
            throw new InvalidOperationException(failure);
        }
    }

    private static async Task<IReadOnlyList<string>> SearchAsync(HttpClient client, string query)
    {
        using var response = await client.GetAsync(new Uri($"/tenant/1/Patient?{query.Replace("|", "%7C", StringComparison.Ordinal)}", UriKind.Relative));
        await RequireAsync(response, HttpStatusCode.OK);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["entry"]?.AsArray()
            .Select(entry => $"{entry!["resource"]!["id"]}/{entry["resource"]!["meta"]!["versionId"]}").ToArray() ?? [];
    }

    private static Task<IReadOnlyList<string>> CurrentWithIdentifierAsync(ReplayFixture fixture, string identifier) =>
        fixture.QueryAsync("""
            SELECT r.ResourceId FROM dbo.Resource r
            JOIN dbo.ResourceType t ON r.ResourceTypeId = t.ResourceTypeId
            WHERE t.Name = 'Patient' AND r.IsHistory = 0 AND r.IsDeleted = 0
              AND EXISTS (
                  SELECT 1 FROM OPENJSON(CONVERT(varchar(max), DECOMPRESS(r.RawResource)), '$.identifier')
                  WITH ([system] nvarchar(max), [value] nvarchar(max)) i
                  WHERE i.[system] = 'urn:race' AND i.[value] = @Identifier)
            """, ("@Identifier", identifier));
}
