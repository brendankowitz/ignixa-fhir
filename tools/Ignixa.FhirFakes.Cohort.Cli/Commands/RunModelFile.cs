// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// Reads and writes a run's <see cref="RunLayout.EffectiveModelFile"/>: <c>{ effectiveModel, overlays, overlayTail? }</c>, the
/// object <see cref="OverlaySelector.RunHash"/> hashes, in canonical form (keys sorted, numbers normalized) and indented. It
/// holds what a <c>plan.json</c> holds of the model, so it loads the same way (<see cref="ModelFiles.LoadRun"/>).
/// </summary>
internal static class RunModelFile
{
    private const string EffectiveModel = "effectiveModel";
    private const string Overlays = "overlays";
    private const string OverlayTail = "overlayTail";

    /// <summary>The file's bytes for <paramref name="run"/>; equal runs give equal bytes.</summary>
    public static byte[] Serialize(OverlaySelector run)
    {
        var document = new JsonObject
        {
            [EffectiveModel] = run.Base.Merged,
            [Overlays] = new JsonArray([.. run.Overlays.Select(overlay => (JsonNode)overlay.Document)]),
        };

        // As in a plan: without overlays the base model already holds the cli layer.
        if (run.Overlays.Count > 0 && run.Tail is { } tail)
        {
            document[OverlayTail] = tail.Patch.DeepClone();
        }

        return Encoding.UTF8.GetBytes(ModelCommand.Indented(JsonNode.Parse(ModelHasher.Canonicalize(document))!));
    }

    /// <summary>Loads the run model <paramref name="json"/> records; <paramref name="source"/> names the file in errors.</summary>
    /// <exception cref="CommandFailedException">With <see cref="ExitCodes.Error"/>: the file is not a run model, or its model or an
    /// overlay is invalid.</exception>
    public static OverlaySelector Load(ReadOnlySpan<byte> json, string source)
    {
        JsonObject document;
        try
        {
            document = JsonNode.Parse(json) as JsonObject ?? throw Malformed(source, "it is not a JSON object");
        }
        catch (JsonException exception)
        {
            throw Malformed(source, exception.Message);
        }

        if (document.FirstOrDefault(property => property.Key is not (EffectiveModel or Overlays or OverlayTail)) is { Key: { } unknown })
        {
            throw Malformed(source, $"it has an unknown property '{unknown}'");
        }

        JsonObject effectiveModel = document[EffectiveModel] as JsonObject ?? throw Malformed(source, $"'{EffectiveModel}' must be an object");
        JsonObject[] overlays = document[Overlays] is JsonArray array && array.All(overlay => overlay is JsonObject)
            ? [.. array.Select(overlay => (JsonObject)overlay!)]
            : throw Malformed(source, $"'{Overlays}' must be an array of overlay objects");
        JsonObject? overlayTail = document.TryGetPropertyValue(OverlayTail, out JsonNode? tail)
            ? tail as JsonObject ?? throw Malformed(source, $"'{OverlayTail}' must be an object")
            : null;
        return ModelFiles.LoadRun(source, effectiveModel, overlays, overlayTail);
    }

    private static CommandFailedException Malformed(string source, string reason) =>
        new(ExitCodes.Error, $"Could not read {source}: {reason}.");
}
