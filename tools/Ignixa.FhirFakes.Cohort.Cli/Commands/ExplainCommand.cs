// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Cli.Corpus;
using Ignixa.FhirFakes.Cohort.Cli.Running;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// The <c>explain</c> verb: finds one resource in a run by id and recomputes, from the run's (model, seed), every fault
/// applied to it, without needing a ledger.
/// </summary>
/// <remarks>
/// <para>The run's shard manifests fix the seed, the model hash and the engine version. The model is the <c>--plan</c>
/// file's, else the layers and overlays of <see cref="ModelLayerOptions"/> when any is given, else the run's own
/// <see cref="RunLayout.EffectiveModelFile"/> (which <c>run</c> writes), else its <c>plan.json</c> when it has one, else the shipped
/// default model; it is refused with <see cref="ExitCodes.Mismatch"/> unless it hashes to the
/// manifests' model hash, as is a run of another engine version or a run whose shards disagree on seed, model or engine.</para>
/// <para>Cost: the parts each manifest lists are read in shard then part order, streaming, until the resource is found, so
/// a miss reads the whole run (constant memory). The patient's index is then found by deriving
/// <see cref="CohortEngine.PatientId"/> for each patient of the shard holding the resource (one hash per patient, at most
/// the shard's patient count), and that one patient is regenerated (twice under a heavy-tail cap).</para>
/// <para>Standard output gets <c>Resource</c>, <c>Kind</c>, <c>Shard</c>, <c>Patient</c> and <c>Faults</c> lines, a pure
/// function of the run and the id; the faults are listed in the order they were applied, as a ledger lists them, and a
/// facility's reference resources (Organization, Location, Medication) belong to no patient and carry none. Exit
/// <see cref="ExitCodes.Error"/> when the id is not a FHIR id or not in the run, or the run cannot be read (a damaged part
/// line is named by part and line), and <see cref="ExitCodes.Mismatch"/> when the regenerated patient does not hold the
/// resource, so the run's parts disagree with its model.</para>
/// </remarks>
internal static class ExplainCommand
{
    private const int MaxFhirIdLength = 64;

    public static Command Create()
    {
        var runOption = new Option<DirectoryInfo>("--run") { Description = "The run directory (holding _manifests/)", Required = true };
        var idOption = new Option<string>("--id") { Description = "The id of the resource to explain", Required = true };
        var modelLayers = new ModelLayerOptions(overlays: true);
        var planOption = new Option<FileInfo?>("--plan")
        {
            Description = $"The plan.json the run was made from; excludes --model, {ModelLayerOptions.CliFlagList} and {ModelLayerOptions.OverlayFlag}. Without it or any " +
                $"model flag, the run's own {RunLayout.EffectiveModelFile} is used when present, else its plan.json, else the shipped default model",
        };

        var command = new Command(
            "explain",
            "Recompute every fault applied to one resource of a run from the run's model and seed, and print its kind, patient and faults");
        command.Options.Add(runOption);
        command.Options.Add(idOption);
        modelLayers.AddTo(command);
        command.Options.Add(planOption);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            TextWriter output = parseResult.InvocationConfiguration.Output;
            TextWriter error = parseResult.InvocationConfiguration.Error;
            try
            {
                string run = parseResult.GetValue(runOption)!.FullName;
                string id = parseResult.GetValue(idOption)!;
                if (!IsFhirId(id))
                {
                    throw Failed($"'{id}' is not a FHIR id (1 to {MaxFhirIdLength} of A-Z, a-z, 0-9, '-' and '.'), so no resource of the run has it.");
                }

                ShardManifest[] manifests = await ReadManifestsAsync(run, cancellationToken);
                ShardManifest identity = CheckIdentity(manifests);
                OverlaySelector model = await LoadModelAsync(parseResult, modelLayers, planOption, run, identity, cancellationToken);
                Located resource = await FindAsync(run, manifests, id, cancellationToken)
                    ?? throw Failed($"Resource id '{id}' is not in the run (searched the parts of {manifests.Length} shards).");
                await output.WriteAsync(Explain(resource, model, identity.Seed));
                return ExitCodes.Ok;
            }
            catch (CommandFailedException failure)
            {
                await error.WriteLineAsync(failure.Message);
                return failure.ExitCode;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await error.WriteLineAsync("explain was cancelled.");
                return ExitCodes.Error;
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                // Part read errors name the part file, not its local path.
                await error.WriteLineAsync($"Could not read the run: {exception.Message}");
                return ExitCodes.Error;
            }
        });

        return command;
    }

    /// <summary>Reads every shard manifest under <paramref name="run"/>, in shard order.</summary>
    private static async Task<ShardManifest[]> ReadManifestsAsync(string run, CancellationToken cancellationToken)
    {
        string directory = Path.Combine(run, RunLayout.ManifestPrefix.TrimEnd('/'));
        string[] paths = Directory.Exists(directory)
            ? [.. Directory.EnumerateFiles(directory).Where(path => path.EndsWith(".json", StringComparison.Ordinal)).Order(StringComparer.Ordinal)]
            : [];
        if (paths.Length == 0)
        {
            throw Failed($"--run holds no shard manifest ({RunLayout.ManifestPrefix}shard-*.json): it is not a run directory, or no shard of it is complete.");
        }

        var manifests = new ShardManifest[paths.Length];
        for (int i = 0; i < paths.Length; i++)
        {
            string name = RunLayout.ManifestPrefix + Path.GetFileName(paths[i]);
            try
            {
                manifests[i] = ShardManifestJson.Parse(await File.ReadAllBytesAsync(paths[i], cancellationToken));
            }
            catch (FormatException exception)
            {
                throw Failed($"The shard manifest {name} is unreadable: {exception.Message}");
            }
        }

        return manifests;
    }

    /// <summary>Returns the manifest whose seed, model hash and engine version every shard shares, after checking the engine.</summary>
    private static ShardManifest CheckIdentity(ShardManifest[] manifests)
    {
        ShardManifest first = manifests[0];
        foreach (ShardManifest other in manifests)
        {
            if ((other.Seed, other.ModelHash, other.EngineVersion) != (first.Seed, first.ModelHash, first.EngineVersion))
            {
                throw Mismatch(
                    $"The run mixes shards of different runs: shard {first.ShardIndex} has seed {first.Seed}, model hash {first.ModelHash} and engine version " +
                    $"{first.EngineVersion}, but shard {other.ShardIndex} has seed {other.Seed}, model hash {other.ModelHash} and engine version {other.EngineVersion}.");
            }
        }

        if (first.EngineVersion != CohortInfo.EngineVersion)
        {
            throw Mismatch(
                $"The run was written by engine version {first.EngineVersion}, but this is engine version {CohortInfo.EngineVersion}, whose output differs; " +
                "explain it with the version that wrote it.");
        }

        return first;
    }

    /// <summary>Loads the model to explain with and checks it is the run's.</summary>
    private static async Task<OverlaySelector> LoadModelAsync(
        ParseResult parseResult,
        ModelLayerOptions modelLayers,
        Option<FileInfo?> planOption,
        string run,
        ShardManifest identity,
        CancellationToken cancellationToken)
    {
        FileInfo? modelFile = modelLayers.ModelFile(parseResult);
        ModelLayer? cliLayer = modelLayers.CliLayer(parseResult);
        IReadOnlyList<string> overlays = modelLayers.Overlays(parseResult);
        FileInfo? plan = parseResult.GetValue(planOption);
        bool layersGiven = modelFile is not null || cliLayer is not null || overlays.Count > 0;
        if (plan is not null && layersGiven)
        {
            throw Failed($"--plan fixes the model; it cannot be combined with --model, {ModelLayerOptions.CliFlagList} or {ModelLayerOptions.OverlayFlag}.");
        }

        var runPlan = new FileInfo(Path.Combine(run, RunLayout.PlanFile));
        var runModel = new FileInfo(Path.Combine(run, RunLayout.EffectiveModelFile));
        (OverlaySelector model, string source) = plan is not null ? (await LoadPlanAsync(plan, "--plan", identity, cancellationToken), "--plan")
            : layersGiven ? (await ModelFiles.LoadRunAsync(modelFile, cliLayer, overlays, cancellationToken), "the given model layers")
            : runModel.Exists ? (await LoadRunModelAsync(runModel, cancellationToken), $"the run's {RunLayout.EffectiveModelFile}")
            : runPlan.Exists ? (await LoadPlanAsync(runPlan, $"the run's {RunLayout.PlanFile}", identity, cancellationToken), $"the run's {RunLayout.PlanFile}")
            : (await ModelFiles.LoadRunAsync(null, null, [], cancellationToken),
                $"the shipped default model, as neither --plan, a model flag, the run's {RunLayout.EffectiveModelFile} nor its {RunLayout.PlanFile} gives one");
        if (!string.Equals(model.Hash, identity.ModelHash, StringComparison.Ordinal))
        {
            throw Mismatch(
                $"the model ({source}) has model hash {model.Hash}, but the run was generated with model hash {identity.ModelHash}. " +
                $"Give the run's model: --plan, or --model and the same {ModelLayerOptions.CliFlagList} and {ModelLayerOptions.OverlayFlag} flags 'run' was given.");
        }

        return model;
    }

    private static async Task<OverlaySelector> LoadRunModelAsync(FileInfo file, CancellationToken cancellationToken)
    {
        byte[] json;
        try
        {
            json = await File.ReadAllBytesAsync(file.FullName, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Failed($"Could not read the run's {RunLayout.EffectiveModelFile}: {exception.Message}");
        }

        return RunModelFile.Load(json, RunLayout.EffectiveModelFile);
    }

    private static async Task<OverlaySelector> LoadPlanAsync(FileInfo file, string source, ShardManifest identity, CancellationToken cancellationToken)
    {
        RunPlan plan;
        try
        {
            plan = RunPlanJson.Parse(await File.ReadAllBytesAsync(file.FullName, cancellationToken));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException)
        {
            throw Failed($"Could not read {source}: {exception.Message}");
        }

        if (plan.Seed != identity.Seed)
        {
            throw Mismatch($"{source} has seed {plan.Seed}, but the run was generated with seed {identity.Seed}; it is not this run's plan.");
        }

        return ModelFiles.LoadPlan(plan);
    }

    /// <summary>
    /// Finds the resource with id <paramref name="id"/> (a FHIR id) in the parts the manifests list, streaming each part, or
    /// returns null when no part holds it.
    /// </summary>
    private static async Task<Located?> FindAsync(string run, ShardManifest[] manifests, string id, CancellationToken cancellationToken)
    {
        // A FHIR id is [A-Za-z0-9-.]{1,64}, which JSON never escapes, so every line holding the resource holds these bytes.
        byte[] needle = Encoding.UTF8.GetBytes($"\"id\":\"{id}\"");
        var reader = new CorpusReader();
        foreach (ShardManifest manifest in manifests)
        {
            foreach (PartRecord part in manifest.Parts)
            {
                string path = Path.Combine(run, part.Path.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path))
                {
                    throw Failed($"The part {part.Path} that shard {manifest.ShardIndex}'s manifest lists is missing; the run is damaged.");
                }

                await foreach (CorpusRecord record in reader.ReadAsync(path, cancellationToken))
                {
                    if (record.Json.Span.IndexOf(needle) < 0)
                    {
                        continue;
                    }

                    Located? located;
                    try
                    {
                        located = Locate(record.Json, id, manifest, part);
                    }
                    catch (JsonException)
                    {
                        // The parser's message would quote the line; its location suffices.
                        throw Failed(string.Create(
                            CultureInfo.InvariantCulture,
                            $"Line {record.LineNumber} of the part {part.Path} is not valid JSON; the run is damaged."));
                    }

                    if (located is not null)
                    {
                        return located;
                    }
                }
            }
        }

        return null;
    }

    // A FHIR id: 1 to 64 of [A-Za-z0-9-.].
    private static bool IsFhirId(string id) =>
        id.Length is > 0 and <= MaxFhirIdLength && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.');

    // Whether one of resources (compact JSON objects the engine wrote) has id as its own id.
    private static bool Holds(IReadOnlyList<byte[]> resources, string id)
    {
        byte[] needle = Encoding.UTF8.GetBytes($"\"id\":\"{id}\"");
        foreach (byte[] resource in resources)
        {
            if (resource.AsSpan().IndexOf(needle) < 0)
            {
                continue;
            }

            using JsonDocument document = JsonDocument.Parse(resource);
            if (FhirReference.StringProperty(document.RootElement, "id") == id)
            {
                return true;
            }
        }

        return false;
    }

    // The resource on this line when its own id is id (not merely an element's), with the patient it names.
    private static Located? Locate(ReadOnlyMemory<byte> line, string id, ShardManifest manifest, PartRecord part)
    {
        using JsonDocument document = JsonDocument.Parse(line);
        JsonElement resource = document.RootElement;
        if (FhirReference.StringProperty(resource, "id") != id)
        {
            return null;
        }

        if (!ResourceKinds.TryGetByName(part.Kind, out ResourceKindInfo? kind))
        {
            throw new UnreachableException($"The manifest parser admits only kind names, not '{part.Kind}'.");
        }

        string? patientId = kind.Kind switch
        {
            < ResourceKind.Patient => null,
            ResourceKind.Patient => id,
            _ => FhirReference.IdOf(resource, "subject", "Patient")
                ?? FhirReference.IdOf(resource, "patient", "Patient")
                ?? throw Failed($"{kind.ResourceType}/{id} in {part.Path} references no patient (neither subject nor patient names one)."),
        };

        return new Located(id, kind, manifest, patientId);
    }

    /// <summary>
    /// Regenerates the resource's patient with a ledger and describes the resource's faults.
    /// </summary>
    /// <exception cref="CommandFailedException">With <see cref="ExitCodes.Mismatch"/> when the regenerated patient does not
    /// hold the resource: its faults could not be the ones applied, so none are claimed.</exception>
    private static string Explain(Located resource, OverlaySelector model, ulong seed)
    {
        string patient = "none (facility reference data)";
        string faults = "none";
        if (resource.PatientId is { } patientId)
        {
            long index = PatientIndex(resource.Shard, patientId, seed);
            var recorder = new FaultRecorder();
            var regenerated = new InMemoryResourceWriter();
            ModelFiles.CreateEngine(model, seed).GeneratePatient(index, regenerated, recorder);
            if (!Holds(regenerated.Stored(resource.Kind.Kind), resource.Id))
            {
                throw Mismatch(string.Create(
                    CultureInfo.InvariantCulture,
                    $"the run's parts disagree with its model: regenerating Patient/{patientId} (index {index}) from the run's model and seed " +
                    $"does not produce {resource.Kind.ResourceType}/{resource.Id}, so its faults cannot be recomputed."));
            }

            string[] applied =
            [
                .. recorder.Records
                    .Where(record => record.Kind == resource.Kind.Kind && string.Equals(record.ResourceId, resource.Id, StringComparison.Ordinal))
                    .Select(record => record.Fault.ToString()),
            ];
            patient = string.Create(CultureInfo.InvariantCulture, $"Patient/{patientId} (index {index})");
            faults = applied.Length == 0 ? "none" : string.Join(", ", applied);
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"""
            Resource: {resource.Kind.ResourceType}/{resource.Id}
            Kind: {resource.Kind.Name}
            Shard: {resource.Shard.ShardIndex}
            Patient: {patient}
            Faults: {faults}

            """).ReplaceLineEndings("\n");
    }

    /// <summary>The index of the patient with id <paramref name="patientId"/> among <paramref name="shard"/>'s patients.</summary>
    private static long PatientIndex(ShardManifest shard, string patientId, ulong seed)
    {
        for (long i = shard.FirstPatient; i < shard.EndPatient; i++)
        {
            if (string.Equals(CohortEngine.PatientId(seed, i), patientId, StringComparison.Ordinal))
            {
                return i;
            }
        }

        throw Failed(
            $"Patient/{patientId} is not one of shard {shard.ShardIndex}'s patients [{shard.FirstPatient}, {shard.EndPatient}) under seed {seed}; " +
            "the run's parts and manifests disagree.");
    }

    private static CommandFailedException Failed(string message) => new(ExitCodes.Error, message);

    private static CommandFailedException Mismatch(string message) => new(ExitCodes.Mismatch, $"Refusing to explain: {message}");

    /// <summary>A resource found in a run: its id and kind, the shard whose part holds it, and its patient (null for reference data).</summary>
    private sealed record Located(string Id, ResourceKindInfo Kind, ShardManifest Shard, string? PatientId);
}
