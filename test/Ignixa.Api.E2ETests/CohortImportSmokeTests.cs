// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.Api.E2ETests._Infrastructure;
using Ignixa.Api.E2ETests._Infrastructure.Collections;
using Ignixa.Domain.Abstractions;
using Ignixa.FhirFakes.Cohort;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Ignixa.Api.E2ETests;

/// <summary>
/// A generated acute-care cohort imports through <c>$import</c> as generated: five patients of the shipped default model at CI
/// scale (chart density 0.1, as <c>--density chart=0.1</c> gives; every kind and fault of the default model stays) are generated
/// in memory, written to blob storage at their run layout paths and imported with the Parameters resource
/// <see cref="ImportManifestBuilder"/> builds, the same one <c>ignixa-cohort run</c> and <c>manifest merge</c> write.
/// </summary>
/// <remarks>
/// The second case imports the same kind of cohort with its inputs reversed, so dependants (observations, administrations)
/// come before what they reference (patients, encounters, medications), to record whether <c>$import</c> is order-sensitive
/// across resource types. Each case uses its own seed, so the two never share a resource id.
/// </remarks>
[Collection(E2ETestCollection.Name)]
public class CohortImportSmokeTests(IgnixaApiFixture fixture)
{
    private const int Patients = 5;

    [SqlFact]
    public Task GivenAFivePatientCohort_WhenImportedInManifestOrder_ThenEveryResourceIsImportedAndReadable() =>
        ImportAndAssertAsync(seed: 4001, reverseInputs: false);

    // The finding: $import is not order-sensitive across resource types; dependants may arrive before what they reference.
    [SqlFact]
    public Task GivenAFivePatientCohort_WhenImportedInReverseTypeOrder_ThenEveryResourceIsStillImportedAndReadable() =>
        ImportAndAssertAsync(seed: 4002, reverseInputs: true);

    private async Task ImportAndAssertAsync(ulong seed, bool reverseInputs)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "cohort-import-smoke", Guid.NewGuid().ToString("N"));
        try
        {
            // Arrange
            await using var application = fixture.WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["BackgroundJobs:Repository"] = "SqlServer",
                        ["DurableTask:Provider"] = "SqlServer",
                        ["DurableTask:SqlServer:TaskHubName"] = "cohortimportsmoke",
                        ["FhirRepository:BaseDirectory"] = Path.Combine(directory, "orchestrations"),
                        ["BlobStorage:Provider"] = "Local",
                        ["BlobStorage:RootDirectory"] = Path.Combine(directory, "blobs"),
                        ["TtlCleanup:Enabled"] = "false",

                        // One file at a time, in input order, so the reversed case really imports dependants first.
                        ["Import:MaxConcurrentFiles"] = "1",
                    })));
            using var client = application.CreateClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            var cancellationToken = timeout.Token;
            var runRoot = $"import/cohort-{seed}-{Guid.NewGuid():N}";
            GeneratedCohort cohort = Generate(seed);
            var blobs = application.Services.GetRequiredService<IBlobStorageClient>();
            foreach ((string path, byte[] ndjson) in cohort.Parts)
            {
                await using var content = new MemoryStream(ndjson);
                await blobs.WriteBlobAsync($"{runRoot}/{path}", content, cancellationToken);
            }

            // A relative prefix, not the absolute URI the CLI insists on: the Local blob provider resolves an input url only as a
            // path under its root directory (LocalFileBlobClient.GetFullPath); only the Azure provider parses https URLs.
            JsonObject parameters = ImportManifestBuilder.Build([cohort.Manifest], runRoot);
            if (reverseInputs)
            {
                ReverseInputs(parameters);
            }

            // Act
            using var request = new StringContent(parameters.ToJsonString(), Encoding.UTF8, "application/fhir+json");
            using var started = await client.PostAsync("/tenant/1/$import", request, cancellationToken);
            started.StatusCode.ShouldBe(HttpStatusCode.Accepted, await started.Content.ReadAsStringAsync(cancellationToken));
            var statusUrl = started.Content.Headers.GetValues("Content-Location").Single();
            JsonNode result = await PollUntilCompletedAsync(client, statusUrl, cancellationToken);

            // Assert
            result["error"]!.AsArray().ShouldBeEmpty(result.ToJsonString());
            result["output"]!.AsArray().Sum(output => output!["count"]!.GetValue<long>()).ShouldBe(cohort.Resources, result.ToJsonString());
            foreach ((string patientId, int observations) in cohort.ObservationsByPatient)
            {
                using var read = await client.GetAsync($"/tenant/1/Patient/{patientId}", cancellationToken);
                read.StatusCode.ShouldBe(HttpStatusCode.OK, await read.Content.ReadAsStringAsync(cancellationToken));
                JsonNode.Parse(await read.Content.ReadAsStringAsync(cancellationToken))!["id"]!.GetValue<string>().ShouldBe(patientId);

                using var search = await client.GetAsync($"/tenant/1/Observation?subject=Patient/{patientId}", cancellationToken);
                var bundle = await search.Content.ReadAsStringAsync(cancellationToken);
                search.StatusCode.ShouldBe(HttpStatusCode.OK, bundle);
                if (observations > 0)
                {
                    (JsonNode.Parse(bundle)!["entry"]?.AsArray().Count ?? 0).ShouldBeGreaterThan(0, $"Patient/{patientId} has {observations} observations");
                }
            }
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    /// <summary>
    /// Generates patients [0, <see cref="Patients"/>) of the shipped default model at chart density 0.1 under <paramref name="seed"/> as one
    /// shard with one part per kind, as <c>ignixa-cohort run</c> lays it out: each facility's reference resources come with
    /// its first patient.
    /// </summary>
    private static GeneratedCohort Generate(ulong seed)
    {
        EffectiveModel model = ModelLoader.Load(
            [new ModelLayer("default", ModelLoader.LoadDefault().Merged), new ModelLayer("cli", (JsonObject)JsonNode.Parse("""{"volumes":{"chart":{"density":0.1}}}""")!)]);
        CohortEngine engine = CohortEngine.Create(model, new EngineOptions(seed));
        var writer = new InMemoryResourceWriter();
        for (long patient = 0; patient < Patients; patient++)
        {
            if (patient == 0 || engine.FacilityOf(patient) != engine.FacilityOf(patient - 1))
            {
                engine.GenerateReference(engine.FacilityOf(patient), writer);
            }

            engine.GeneratePatient(patient, writer);
        }

        Dictionary<string, KindTotals> kinds = [];
        List<PartRecord> parts = [];
        List<(string Path, byte[] Ndjson)> files = [];
        Dictionary<string, int> observationsByPatient = Enumerable.Range(0, Patients)
            .ToDictionary(patient => CohortEngine.PatientId(seed, patient), _ => 0, StringComparer.Ordinal);
        foreach (ResourceKindInfo kind in ResourceKinds.All)
        {
            IReadOnlyList<byte[]> resources = writer.Get(kind.Kind);
            if (resources.Count == 0)
            {
                continue;
            }

            byte[] ndjson = [.. resources.SelectMany(resource => resource.Append((byte)'\n'))];
            string path = RunLayout.PartPath(kind.Kind, shard: 0, part: 0, compressed: false);
            kinds.Add(kind.Name, new KindTotals(resources.Count, ndjson.Length));
            parts.Add(new PartRecord(kind.Name, path, ndjson.Length, resources.Count, Convert.ToHexStringLower(SHA256.HashData(ndjson))));
            files.Add((path, ndjson));
            if (kind.ResourceType == "Observation")
            {
                foreach (byte[] resource in resources)
                {
                    string? subject = JsonNode.Parse(resource)!["subject"]?["reference"]?.GetValue<string>();
                    if (subject is not null && observationsByPatient.ContainsKey(subject["Patient/".Length..]))
                    {
                        observationsByPatient[subject["Patient/".Length..]]++;
                    }
                }
            }
        }

        var manifest = new ShardManifest(
            ShardIndex: 0,
            FirstPatient: 0,
            EndPatient: Patients,
            kinds,
            parts,
            FaultCounts: new Dictionary<string, long>(),
            model.Hash,
            CohortInfo.EngineVersion,
            seed,
            Truncations: 0,
            Compressed: false);
        return new GeneratedCohort(manifest, files, kinds.Values.Sum(totals => totals.Resources), observationsByPatient);
    }

    /// <summary>Reverses the order of the <c>input</c> parameters, keeping <c>inputFormat</c> and <c>mode</c> first.</summary>
    private static void ReverseInputs(JsonObject parameters)
    {
        JsonArray parameter = parameters["parameter"]!.AsArray();
        JsonNode[] inputs = [.. parameter.Where(p => p!["name"]!.GetValue<string>() == "input").Select(p => p!)];
        foreach (JsonNode input in inputs)
        {
            parameter.Remove(input);
        }

        foreach (JsonNode input in inputs.Reverse())
        {
            parameter.Add(input);
        }
    }

    private static async Task<JsonNode> PollUntilCompletedAsync(HttpClient client, string statusUrl, CancellationToken cancellationToken)
    {
        while (true)
        {
            using var response = await client.GetAsync(statusUrl, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.StatusCode != HttpStatusCode.Accepted)
            {
                response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
                return JsonNode.Parse(body)!;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }
    }

    /// <summary>A cohort as written to blob storage: its shard manifest, its part files and what the server should hold after import.</summary>
    private sealed record GeneratedCohort(
        ShardManifest Manifest,
        IReadOnlyList<(string Path, byte[] Ndjson)> Parts,
        long Resources,
        IReadOnlyDictionary<string, int> ObservationsByPatient);
}
