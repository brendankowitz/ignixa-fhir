// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Learning;

/// <summary>
/// <c>learn</c>, <c>run</c> and <c>verify</c> end to end over a synthetic corpus whose lab codes share nothing with the
/// shipped default model's panels, as a corpus coding its labs in a local code system does: the learner derives the
/// panels from the corpus's co-drawn codes, and a run of the learned model verifies against it.
/// </summary>
public sealed class DisjointLabCodesTests : IDisposable
{
    private const int CorpusPatients = 50;
    private const string RunPatients = "100";
    private const string LocalPrefix = "local-";

    private readonly TempDirectory _temp = new();

    public DisjointLabCodesTests() => Directory.CreateDirectory(_temp.Path);

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task GivenACorpusWhoseLabCodesShareNothingWithTheDefaultPanels_WhenLearnedRunAndVerified_ThenVerificationPasses()
    {
        // Arrange
        (string corpus, string kinds) = WriteCorpus(_temp.Sub("corpus"));
        string layer = _temp.Sub("learned-model.json");
        string run = _temp.Sub("run");

        // Act
        (int learned, string learnError) = await InvokeAsync(LearnCommand.Create(), ["--input", corpus, "--kinds", kinds, "--out", layer]);
        learned.ShouldBe(ExitCodes.Ok, learnError);
        EffectiveModel model = await ModelFiles.LoadAsync(new FileInfo(layer), cliLayer: null, CancellationToken.None);
        (int generated, string runError) = await InvokeAsync(RunCommand.Create(_ => null), ["--patients", RunPatients, "--out", run, "--model", layer]);
        generated.ShouldBe(ExitCodes.Ok, runError);
        (int verified, string verifyError) = await InvokeAsync(VerifyCommand.Create(), ["--sample", run, "--model", layer]);

        // Assert
        model.Model.Panels.Count.ShouldBeGreaterThan(1);
        model.Model.Panels.Keys.ShouldAllBe(name => name.StartsWith("learned-", StringComparison.Ordinal));
        model.Model.Panels.Values.SelectMany(panel => panel.Items).ShouldAllBe(code => code.StartsWith(LocalPrefix, StringComparison.Ordinal));
        model.Model.Items.Lab.Keys.ShouldAllBe(code => code.StartsWith(LocalPrefix, StringComparison.Ordinal));
        JsonNode report = JsonNode.Parse(await File.ReadAllBytesAsync(Path.Combine(run, VerifyCommand.DefaultReportDirectory, VerifyCommand.JsonReport)))!;
        string failed = string.Join(
            "; ",
            report["checks"]!.AsArray().Where(check => (string)check!["status"]! == "fail").Select(check => $"{check!["path"]}: {check["note"]}"));
        verified.ShouldBe(ExitCodes.Ok, $"{verifyError} {failed}");
        report["checks"]!.AsArray().ShouldContain(check => ((string)check!["path"]!).StartsWith("$.panels", StringComparison.Ordinal) && (string)check["status"]! == "pass");
    }

    // The shipped default model with every lab code renamed into a local code system, panels and baselines following.
    private static EffectiveModel LocalCodedModel()
    {
        JsonObject merged = RunHarness.DefaultModel.Merged;
        Dictionary<string, string> renamed = merged["items"]!["lab"]!.AsObject()
            .Select((entry, index) => (entry.Key, Local: string.Create(CultureInfo.InvariantCulture, $"{LocalPrefix}{index + 1:D2}")))
            .ToDictionary(entry => entry.Key, entry => entry.Local, StringComparer.Ordinal);

        var lab = new JsonObject();
        var baselines = new JsonObject();
        foreach ((string code, string local) in renamed)
        {
            lab[code] = null;
            lab[local] = merged["items"]!["lab"]![code]!.DeepClone();
            if (merged["baselines"]?[code] is { } baseline)
            {
                baselines[code] = null;
                baselines[local] = baseline.DeepClone();
            }
        }

        var panels = new JsonObject();
        foreach ((string name, JsonNode? panel) in merged["panels"]!.AsObject())
        {
            panels[name] = new JsonObject { ["items"] = new JsonArray([.. panel!["items"]!.AsArray().Select(code => (JsonNode)renamed[(string)code!])]) };
        }

        var patch = new JsonObject
        {
            ["items"] = new JsonObject { ["lab"] = lab },
            ["baselines"] = baselines,
            ["panels"] = panels,
            ["volumes"] = new JsonObject { ["chart"] = new JsonObject { ["density"] = 0.1 } },
        };
        return RunHarness.Patched(patch.ToJsonString());
    }

    private static async Task<(int Exit, string Error)> InvokeAsync(Command command, string[] args)
    {
        using var error = new StringWriter();
        int exit = await command.Parse(args).InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = error });
        return (exit, error.ToString());
    }

    // The engine's output for the local-coded model's first patients, one NDJSON per kind, and the kind map recognizing
    // it by profile.
    private static (string Corpus, string Kinds) WriteCorpus(string directory)
    {
        EffectiveModel model = LocalCodedModel();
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
            if (lines.Count > 0)
            {
                File.WriteAllBytes(Path.Combine(directory, $"{info.ResourceType}-{info.PathSegment}.ndjson"), [.. lines.SelectMany(json => json.Append((byte)'\n'))]);
            }
        }

        string kinds = Path.Combine(Path.GetDirectoryName(directory)!, "kinds.json");
        File.WriteAllText(kinds, new JsonObject { ["byProfile"] = byProfile }.ToJsonString());
        return (directory, kinds);
    }
}
