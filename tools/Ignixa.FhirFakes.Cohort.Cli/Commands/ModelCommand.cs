// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.CommandLine;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// The <c>model</c> verb: <c>show</c> prints an effective model, <c>validate</c> reports every problem in one, and
/// <c>diff</c> lists the JSON paths where two effective models differ. Each reads the same layers as <c>run</c> and
/// <c>plan</c> (the shipped default model, <c>--model</c>, then the <c>cli</c> flags); <c>show</c> and <c>validate</c> also take
/// <c>--overlay</c>, applied between <c>--model</c> and the <c>cli</c> flags.
/// </summary>
/// <remarks>
/// Models are shown and compared in their canonical form (the form <see cref="ModelHasher"/> hashes: keys sorted, numbers
/// normalized), so key order and number spelling never show up as differences.
/// </remarks>
internal static class ModelCommand
{
    /// <summary>How the tool writes indented JSON files; see <see cref="Indented"/>.</summary>
    internal static readonly JsonWriterOptions IndentedOptions = new()
    {
        Indented = true,
        NewLine = "\n",

        // Model text such as displays and URLs stays readable; the output is never embedded in HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions CompactOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static Command Create()
    {
        var command = new Command("model", "Show, validate or diff effective cohort models");
        command.Subcommands.Add(CreateShow());
        command.Subcommands.Add(CreateValidate());
        command.Subcommands.Add(CreateDiff());
        return command;
    }

    private static Command CreateShow()
    {
        var layers = new ModelLayerOptions(overlays: true);
        var asLayerOption = new Option<bool>("--as-layer")
        {
            Description = "Print a --model file that reproduces this effective model and its hash: the model plus an explicit null for " +
                $"every member of the shipped default model that the layers deleted. Refused with {ModelLayerOptions.OverlayFlag}: an overlay " +
                "applies to some patients only, so no --model file reproduces a run with overlays",
        };
        var command = new Command(
            "show",
            "Print the effective model as canonical JSON on standard output and its model hash on standard error. Without --as-layer " +
            "the output is not a faithful --model file when the layers delete members, since --model merges over the shipped default, " +
            $"which restores them. With {ModelLayerOptions.OverlayFlag}, prints the model of a patient every given overlay selects " +
            "(their patches applied in order, under the cli flags) and also the run's model hash, which run manifests record");
        command.Options.Add(asLayerOption);
        layers.AddTo(command);
        command.SetAction((parseResult, cancellationToken) => GuardedAsync(parseResult, async (output, error) =>
        {
            bool asLayer = parseResult.GetValue(asLayerOption);
            if (asLayer && layers.Overlays(parseResult).Count > 0)
            {
                throw new CommandFailedException(
                    ExitCodes.Error,
                    $"--as-layer cannot be combined with {ModelLayerOptions.OverlayFlag}: an overlay's patch applies only to the patients it selects, so " +
                    $"no --model file reproduces a run with overlays. Drop {ModelLayerOptions.OverlayFlag} to print the base model as a layer, and give " +
                    "the overlays to run or plan.");
            }

            // Without overlays only the model is loaded, so show still prints a model the engine rejects (validate says why).
            OverlaySelector? run = layers.Overlays(parseResult).Count > 0 ? await layers.LoadRunAsync(parseResult, cancellationToken) : null;
            EffectiveModel model = run is null ? await layers.LoadAsync(parseResult, cancellationToken) : run.ModelFor((1 << run.Overlays.Count) - 1);
            JsonNode shown = asLayer ? AsLayer(model, ModelLoader.LoadDefault()) : Canonical(model);
            await output.WriteAsync(Indented(shown));
            await error.WriteLineAsync($"Model hash: {model.Hash}");
            if (run is not null)
            {
                await error.WriteLineAsync($"Run model hash (base model, overlays and cli layer; recorded in run manifests): {run.Hash}");
            }

            return ExitCodes.Ok;
        }));
        return command;
    }

    private static Command CreateValidate()
    {
        var layers = new ModelLayerOptions(overlays: true);
        var command = new Command(
            "validate",
            "Validate the effective model, including what the engine needs of it, and every combination of the given overlays; prints every " +
            "error by JSON path (exit 1 on errors)");
        layers.AddTo(command);
        command.SetAction((parseResult, cancellationToken) => GuardedAsync(parseResult, async (output, error) =>
        {
            OverlaySelector run;
            try
            {
                ModelLayer? cliLayer = layers.CliLayer(parseResult);
                EffectiveModel model = ModelLoader.Load(await ModelFiles.ReadLayersAsync(layers.ModelFile(parseResult), cliLayer, cancellationToken));

                // Building the selector builds every overlay combination's providers, which check what only the engine needs, such
                // as the canonicals its emitters write.
                run = OverlaySelector.Create(model, await ModelFiles.ReadOverlaysAsync(layers.Overlays(parseResult), cancellationToken), cliLayer);
                CohortEngine.Create(run, new EngineOptions(Seed: 0));
            }
            catch (ModelValidationException exception)
            {
                foreach (ModelError modelError in exception.Errors)
                {
                    await error.WriteLineAsync(modelError.ToString());
                }

                return ExitCodes.Error;
            }

            await output.WriteLineAsync(run.Overlays.Count == 0
                ? $"The model is valid; model hash {run.Hash}."
                : $"The model and its {run.Overlays.Count} overlays are valid; run model hash {run.Hash}.");
            return ExitCodes.Ok;
        }));
        return command;
    }

    private static Command CreateDiff()
    {
        var layers = new ModelLayerOptions();
        var baseOption = new Option<FileInfo?>("--base")
        {
            Description = "Model layer applied over the shipped default model to give the model compared against; defaults to the shipped default model",
        };
        var command = new Command(
            "diff",
            "List the JSON paths where the effective model differs from --base: '+ path: value' added, '- path: value' removed, '~ path: old -> new' changed");
        command.Options.Add(baseOption);
        layers.AddTo(command);
        command.SetAction((parseResult, cancellationToken) => GuardedAsync(parseResult, async (output, _) =>
        {
            EffectiveModel before = await ModelFiles.LoadAsync(parseResult.GetValue(baseOption), cliLayer: null, cancellationToken);
            EffectiveModel after = await layers.LoadAsync(parseResult, cancellationToken);
            List<string> differences = [];
            Diff(Canonical(before), Canonical(after), ModelPath.Root, differences);
            await output.WriteAsync(differences.Count == 0 ? "No differences.\n" : string.Concat(differences.Select(line => line + "\n")));
            return ExitCodes.Ok;
        }));
        return command;
    }

    private static async Task<int> GuardedAsync(ParseResult parseResult, Func<TextWriter, TextWriter, Task<int>> action)
    {
        TextWriter error = parseResult.InvocationConfiguration.Error;
        try
        {
            return await action(parseResult.InvocationConfiguration.Output, error);
        }
        catch (CommandFailedException failure)
        {
            await error.WriteLineAsync(failure.Message);
            return failure.ExitCode;
        }
    }

    private static JsonNode Canonical(EffectiveModel model) => JsonNode.Parse(ModelHasher.Canonicalize(model.Merged))!;

    /// <summary>
    /// The merge patch that turns <paramref name="baseline"/> into <paramref name="model"/>: the whole model, plus
    /// <c>null</c> for every member of the baseline the model lacks, recursively through objects present in both. Merged
    /// over the baseline it yields the model's merged document exactly (arrays and scalars replace; objects merge; the
    /// nulls delete), so the same hash.
    /// </summary>
    private static JsonNode AsLayer(EffectiveModel model, EffectiveModel baseline)
    {
        JsonObject layer = model.Merged;
        JsonMergePatch.AddDeletions(layer, baseline.Merged);
        return JsonNode.Parse(ModelHasher.Canonicalize(layer))!;
    }

    /// <summary>Writes <paramref name="node"/> as indented JSON with <c>\n</c> line ends and a final newline.</summary>
    internal static string Indented(JsonNode node)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, IndentedOptions))
        {
            node.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n";
    }

    /// <summary>Recurses through objects; any other pair of values (arrays included, as merge patches replace them) differs as a whole.</summary>
    private static void Diff(JsonNode? before, JsonNode? after, string path, List<string> differences)
    {
        if (before is JsonObject beforeObject && after is JsonObject afterObject)
        {
            foreach (string name in beforeObject.Select(p => p.Key).Union(afterObject.Select(p => p.Key)).Order(StringComparer.Ordinal))
            {
                string child = ModelPath.Property(path, name);
                bool inBefore = beforeObject.TryGetPropertyValue(name, out JsonNode? beforeValue);
                bool inAfter = afterObject.TryGetPropertyValue(name, out JsonNode? afterValue);
                if (!inAfter)
                {
                    differences.Add($"- {child}: {Compact(beforeValue)}");
                }
                else if (!inBefore)
                {
                    differences.Add($"+ {child}: {Compact(afterValue)}");
                }
                else
                {
                    Diff(beforeValue, afterValue, child, differences);
                }
            }
        }
        else if (!JsonNode.DeepEquals(before, after))
        {
            differences.Add($"~ {path}: {Compact(before)} -> {Compact(after)}");
        }
    }

    private static string Compact(JsonNode? node) => node?.ToJsonString(CompactOptions) ?? "null";
}
