// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Learning;

/// <summary>
/// <c>learn</c>, <c>run</c> and <c>verify</c> end to end over a synthetic corpus that codes its diagnoses and procedures in
/// two local code systems, each code always in its own but for a few mis-coded records: the learned model carries each
/// code's system, learns the mis-coding as the fallback rate (not the split between the systems), and a run of it verifies.
/// </summary>
public sealed class CodeSystemSplitTests : IDisposable
{
    private const int CorpusPatients = 60;
    private const string RunPatients = "100";
    private const string SystemA = "http://example.org/fhir/CodeSystem/local-a";
    private const string SystemB = "http://example.org/fhir/CodeSystem/local-b";

    // One record in fifty is coded in the other system.
    private const ulong MiscodedOneIn = 50;

    private static readonly (ResourceKind Kind, string Catalog)[] Recoded =
    [
        (ResourceKind.HospitalCondition, "diagnosis"),
        (ResourceKind.EdCondition, "diagnosis"),
        (ResourceKind.HospitalProcedure, "procedure"),
        (ResourceKind.EdProcedure, "edProcedure"),
        (ResourceKind.IcuProcedure, "icuProcedure"),
    ];

    private readonly TempDirectory _temp = new();

    public CodeSystemSplitTests() => Directory.CreateDirectory(_temp.Path);

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task GivenACorpusCodingEachDiagnosisAndProcedureInOneOfTwoLocalSystems_WhenLearnedRunAndVerified_ThenTheSystemsCarryThroughAndVerificationPasses()
    {
        // Arrange
        EffectiveModel corpusModel = RunHarness.RunModel;
        (string corpus, string kinds) = WriteCorpus(corpusModel, _temp.Sub("corpus"));
        string layer = _temp.Sub("learned-model.json");
        string run = _temp.Sub("run");

        // Act
        (int learned, string learnError) = await InvokeAsync(LearnCommand.Create(), ["--input", corpus, "--kinds", kinds, "--out", layer]);
        learned.ShouldBe(ExitCodes.Ok, learnError);
        EffectiveModel model = await ModelFiles.LoadAsync(new FileInfo(layer), cliLayer: null, CancellationToken.None);
        (int generated, string runError) = await InvokeAsync(RunCommand.Create(_ => null), ["--patients", RunPatients, "--out", run, "--model", layer]);
        generated.ShouldBe(ExitCodes.Ok, runError);
        (int verified, string verifyError) = await InvokeAsync(VerifyCommand.Create(), ["--sample", run, "--model", layer]);

        // Assert: the learned entries carry their codes' systems, and the fallback rate is the mis-coding, not the split.
        foreach ((string code, CodedItemSpec entry) in model.Model.Items.Diagnosis)
        {
            entry.System.ShouldBe(SystemOf(corpusModel, "diagnosis", code), code);
        }

        model.Model.Items.Diagnosis.Values.Select(entry => entry.System).Distinct().Count().ShouldBe(2);
        model.Model.Messiness.Faults["CodeSystemFallback"]["HospitalCondition"].ShouldBeLessThan(0.1);
        model.Model.Messiness.Faults["CodeSystemFallback"]["HospitalProcedure"].ShouldBeLessThan(0.1);

        string local = model.Model.Canonicals[CohortShapes.LocalCodeSystemKey];
        string?[] systems = [.. Resources(run, "Condition").Select(condition => (string?)condition["code"]!["coding"]?[0]?["system"]).Where(system => system is not null)];
        systems.ShouldContain(SystemA);
        systems.ShouldContain(SystemB);
        systems.ShouldAllBe(system => system == SystemA || system == SystemB || system == local);

        JsonNode report = JsonNode.Parse(await File.ReadAllBytesAsync(Path.Combine(run, VerifyCommand.DefaultReportDirectory, VerifyCommand.JsonReport)))!;
        string failed = string.Join(
            "; ",
            report["checks"]!.AsArray().Where(check => (string)check!["status"]! == "fail").Select(check => $"{check!["path"]}: {check["note"]}"));
        verified.ShouldBe(ExitCodes.Ok, $"{verifyError} {failed}");
    }

    // The system a code is coded in: alternating by the code's ordinal rank in its catalog.
    private static string SystemOf(EffectiveModel model, string catalog, string code)
    {
        int rank = model.Model.Items.CodedCatalogs().Single(entry => entry.Name == catalog).Catalog.Keys.Order(StringComparer.Ordinal).ToList().IndexOf(code);
        rank.ShouldBeGreaterThanOrEqualTo(0, $"{catalog}.{code}");
        return rank % 2 == 0 ? SystemA : SystemB;
    }

    // Every resource of the run's NDJSON part files with the resource type.
    private static IEnumerable<JsonObject> Resources(string run, string resourceType) =>
        Directory.EnumerateFiles(run, "*.ndjson", SearchOption.AllDirectories)
            .SelectMany(File.ReadLines)
            .Where(line => line.Length > 0)
            .Select(line => JsonNode.Parse(line)!.AsObject())
            .Where(resource => (string?)resource["resourceType"] == resourceType);

    private static async Task<(int Exit, string Error)> InvokeAsync(Command command, string[] args)
    {
        using var error = new StringWriter();
        int exit = await command.Parse(args).InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = error });
        return (exit, error.ToString());
    }

    // The engine's output for the model's first patients, one NDJSON per kind, its diagnoses and procedures recoded into the
    // two systems (a few mis-coded), and the kind map recognizing it by profile.
    private static (string Corpus, string Kinds) WriteCorpus(EffectiveModel model, string directory)
    {
        CohortEngine engine = CohortEngine.Create(model, new EngineOptions(RunHarness.Seed));
        var writer = new InMemoryResourceWriter();
        for (long patient = 0; patient < CorpusPatients; patient++)
        {
            if (patient % model.Model.Topology.PatientsPerFacility == 0)
            {
                engine.GenerateReference(patient / model.Model.Topology.PatientsPerFacility, writer);
            }

            engine.GeneratePatient(patient, writer);
        }

        Directory.CreateDirectory(directory);
        var shapes = CohortShapes.FromCanonicals(model.Model.Canonicals);
        var byProfile = new JsonObject();
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            byProfile[shapes.ProfileOf(info.Kind)] = info.Name;
            IReadOnlyList<byte[]> lines = writer.Get(info.Kind);
            string? catalog = Recoded.Where(entry => entry.Kind == info.Kind).Select(entry => entry.Catalog).SingleOrDefault();
            if (lines.Count > 0)
            {
                IEnumerable<byte[]> written = catalog is null ? lines : lines.Select((json, index) => Recode(model, info.Kind, catalog, index, json));
                File.WriteAllBytes(Path.Combine(directory, $"{info.ResourceType}-{info.PathSegment}.ndjson"), [.. written.SelectMany(json => json.Append((byte)'\n'))]);
            }
        }

        string kinds = Path.Combine(Path.GetDirectoryName(directory)!, "kinds.json");
        File.WriteAllText(kinds, new JsonObject { ["byProfile"] = byProfile }.ToJsonString());
        return (directory, kinds);
    }

    // The record with its coding in its code's system, or in the other one for one record in MiscodedOneIn; a text-only
    // code is kept.
    private static byte[] Recode(EffectiveModel model, ResourceKind kind, string catalog, int index, byte[] json)
    {
        JsonObject resource = JsonNode.Parse(json)!.AsObject();
        if (resource["code"]!["coding"]?[0] is not JsonObject coding)
        {
            return json;
        }

        string system = SystemOf(model, catalog, (string)coding["code"]!);
        if (StableHash.Mix(((ulong)kind << 32) | (uint)index) % MiscodedOneIn == 0)
        {
            system = system == SystemA ? SystemB : SystemA;
        }

        coding["system"] = system;
        return Encoding.UTF8.GetBytes(resource.ToJsonString());
    }
}
