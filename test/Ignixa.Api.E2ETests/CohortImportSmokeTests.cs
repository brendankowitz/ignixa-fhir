// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.Api.E2ETests._Infrastructure;
using Ignixa.Api.E2ETests._Infrastructure.Collections;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Operations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Shouldly;

namespace Ignixa.Api.E2ETests;

/// <summary>
/// A generated acute-care cohort imports through <c>$import</c> as <c>ignixa-cohort run</c> writes it: the command generates five
/// patients of the shipped default model at CI scale (<c>--density chart=0.1</c>; every kind and fault of the default model
/// stays) under the root of the server's local blob storage, with the relative <c>--url-prefix</c> documented for it, and the
/// <c>import-manifest.json</c> it writes is what is posted.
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
            var blobRoot = Path.Combine(directory, "blobs");
            await using var application = fixture.WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["BackgroundJobs:Repository"] = "SqlServer",
                        ["DurableTask:Provider"] = "SqlServer",
                        ["DurableTask:SqlServer:TaskHubName"] = "cohortimportsmoke",
                        ["FhirRepository:BaseDirectory"] = Path.Combine(directory, "orchestrations"),
                        ["BlobStorage:Provider"] = "Local",
                        ["BlobStorage:RootDirectory"] = blobRoot,
                        ["TtlCleanup:Enabled"] = "false",

                        // One file at a time, in input order, so the reversed case really imports dependants first.
                        ["Import:MaxConcurrentFiles"] = "1",
                    })));
            using var client = application.CreateClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            var cancellationToken = timeout.Token;
            var runRoot = $"import/cohort-{seed}-{Guid.NewGuid():N}";
            GeneratedCohort cohort = await GenerateAsync(seed, Path.Combine(blobRoot, runRoot), runRoot, cancellationToken);
            JsonObject parameters = cohort.ImportManifest;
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
    /// Runs <c>ignixa-cohort run</c> for <see cref="Patients"/> patients into <paramref name="run"/>, asserting that it accepts
    /// <paramref name="urlPrefix"/>, and reads back what it wrote.
    /// </summary>
    private static async Task<GeneratedCohort> GenerateAsync(ulong seed, string run, string urlPrefix, CancellationToken cancellationToken)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        string[] args =
        [
            "--seed", seed.ToString(CultureInfo.InvariantCulture),
            "--patients", Patients.ToString(CultureInfo.InvariantCulture),
            "--density", "chart=0.1",
            "--out", run,
            "--url-prefix", urlPrefix,
        ];
        int exit = await RunCommand.Create(_ => null).Parse(args)
            .InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, cancellationToken);
        exit.ShouldBe(0, error.ToString());

        ShardManifest manifest = ShardManifestJson.Parse(await File.ReadAllBytesAsync(Path.Combine(run, RunLayout.ManifestPath(0)), cancellationToken));
        Dictionary<string, int> observationsByPatient = Enumerable.Range(0, Patients)
            .ToDictionary(patient => CohortEngine.PatientId(seed, patient), _ => 0, StringComparer.Ordinal);
        foreach (PartRecord part in manifest.Parts.Where(part => part.Path.StartsWith("Observation/", StringComparison.Ordinal)))
        {
            await foreach (string resource in File.ReadLinesAsync(Path.Combine(run, part.Path), cancellationToken))
            {
                string? subject = JsonNode.Parse(resource)!["subject"]?["reference"]?.GetValue<string>();
                if (subject is not null && observationsByPatient.ContainsKey(subject["Patient/".Length..]))
                {
                    observationsByPatient[subject["Patient/".Length..]]++;
                }
            }
        }

        JsonNode importManifest = JsonNode.Parse(await File.ReadAllBytesAsync(Path.Combine(run, RunLayout.ImportManifestFile), cancellationToken))!;
        return new GeneratedCohort(importManifest.AsObject(), manifest.Kinds.Values.Sum(totals => totals.Resources), observationsByPatient);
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

    /// <summary>A cohort as written to blob storage: its import manifest and what the server should hold after import.</summary>
    private sealed record GeneratedCohort(
        JsonObject ImportManifest,
        long Resources,
        IReadOnlyDictionary<string, int> ObservationsByPatient);
}
