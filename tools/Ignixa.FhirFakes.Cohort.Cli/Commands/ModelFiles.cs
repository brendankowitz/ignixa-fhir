// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// Loads models and builds engines for commands, turning model problems into one-line
/// <see cref="CommandFailedException"/>s (exit <see cref="ExitCodes.Error"/>) instead of stack traces.
/// </summary>
internal static class ModelFiles
{
    private const string EngineRejects = "The model cannot drive the engine";
    private const string OverlaysRejected = "The model with its overlays cannot drive the engine";

    /// <summary>
    /// Loads the effective model of the layers <see cref="ReadLayersAsync"/> reads.
    /// </summary>
    /// <exception cref="CommandFailedException">The file cannot be read or the model is invalid.</exception>
    public static async Task<EffectiveModel> LoadAsync(FileInfo? modelFile, ModelLayer? cliLayer, CancellationToken cancellationToken)
    {
        try
        {
            return ModelLoader.Load(await ReadLayersAsync(modelFile, cliLayer, cancellationToken));
        }
        catch (ModelValidationException exception)
        {
            throw Invalid("Could not load the model", exception);
        }
    }

    /// <summary>
    /// Returns the layers in the order they apply, last wins: the shipped default model, <paramref name="modelFile"/>
    /// (when given) as one layer named after the file, then <paramref name="cliLayer"/> (when given).
    /// </summary>
    /// <exception cref="ModelValidationException">The file is not a valid layer.</exception>
    /// <exception cref="CommandFailedException">The file cannot be read.</exception>
    public static async Task<IReadOnlyList<ModelLayer>> ReadLayersAsync(FileInfo? modelFile, ModelLayer? cliLayer, CancellationToken cancellationToken)
    {
        List<ModelLayer> layers = [ModelLoader.ReadDefaultLayer()];
        if (modelFile is not null)
        {
            byte[] json;
            try
            {
                json = await File.ReadAllBytesAsync(modelFile.FullName, cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new CommandFailedException(ExitCodes.Error, $"Could not load the model: {exception.Message}");
            }

            layers.Add(ModelLoader.ReadLayer(modelFile.Name, json));
        }

        if (cliLayer is not null)
        {
            layers.Add(cliLayer);
        }

        return layers;
    }

    /// <summary>
    /// Loads the run model: the effective model of <see cref="ReadLayersAsync"/>'s layers as the base, with
    /// <paramref name="overlays"/> (each a shipped overlay name or a file, see <see cref="ReadOverlayAsync"/>) applied in order
    /// and <paramref name="cliLayer"/> re-applied over them.
    /// </summary>
    /// <exception cref="CommandFailedException">A file cannot be read, an overlay is unknown, or the model or an overlay is invalid.</exception>
    public static async Task<OverlaySelector> LoadRunAsync(FileInfo? modelFile, ModelLayer? cliLayer, IReadOnlyList<string> overlays, CancellationToken cancellationToken)
    {
        EffectiveModel model = await LoadAsync(modelFile, cliLayer, cancellationToken);
        IReadOnlyList<Overlay> read;
        try
        {
            read = await ReadOverlaysAsync(overlays, cancellationToken);
        }
        catch (ModelValidationException exception)
        {
            throw Invalid("Could not load the overlays", exception);
        }

        try
        {
            return OverlaySelector.Create(model, read, cliLayer);
        }
        catch (ModelValidationException exception)
        {
            throw Invalid(read.Count == 0 ? EngineRejects : OverlaysRejected, exception);
        }
    }

    /// <summary>Reads every overlay of <paramref name="overlays"/>, in order.</summary>
    /// <exception cref="ModelValidationException">An overlay document is invalid; each message names the overlay.</exception>
    /// <exception cref="CommandFailedException">A file cannot be read or no shipped overlay has the name.</exception>
    public static async Task<IReadOnlyList<Overlay>> ReadOverlaysAsync(IReadOnlyList<string> overlays, CancellationToken cancellationToken)
    {
        List<Overlay> read = [];
        foreach (string overlay in overlays)
        {
            read.Add(await ReadOverlayAsync(overlay, cancellationToken));
        }

        return read;
    }

    /// <summary>
    /// Reads one <c>--overlay</c> value: a value holding a path separator or ending in <c>.json</c> is a file; any other value
    /// names a shipped overlay (<see cref="Overlay.EmbeddedNames"/>). So <c>./septic-icu.json</c> reads a local file even when
    /// a shipped overlay has the same name.
    /// </summary>
    /// <exception cref="ModelValidationException">The overlay document is invalid; each message names the overlay.</exception>
    /// <exception cref="CommandFailedException">The file cannot be read or no shipped overlay has the name.</exception>
    public static async Task<Overlay> ReadOverlayAsync(string overlay, CancellationToken cancellationToken)
    {
        bool isFile = overlay.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            || overlay.Contains('/', StringComparison.Ordinal)
            || overlay.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal);
        try
        {
            if (!isFile)
            {
                return Overlay.LoadEmbedded(overlay);
            }

            byte[] json;
            try
            {
                json = await File.ReadAllBytesAsync(overlay, cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new CommandFailedException(ExitCodes.Error, $"Could not read overlay {overlay}: {exception.Message}");
            }

            return Overlay.Parse(json);
        }
        catch (ArgumentException exception)
        {
            throw new CommandFailedException(ExitCodes.Error, $"--overlay {overlay}: {exception.Message} A file path must hold a path separator or end in .json.");
        }
        catch (ModelValidationException exception)
        {
            throw new ModelValidationException([.. exception.Errors.Select(error => error with { Message = $"Overlay {overlay}: {error.Message}" })]);
        }
    }

    /// <summary>
    /// Loads a plan's run model: its effective model as the only layer of the base, with its overlays and cli layer, if any.
    /// </summary>
    /// <exception cref="CommandFailedException">The model or an overlay is invalid.</exception>
    public static OverlaySelector LoadPlan(RunPlan plan) => LoadRun("plan", plan.EffectiveModel, plan.Overlays, plan.OverlayTail);

    /// <summary>
    /// Loads a recorded run model: <paramref name="effectiveModel"/> (a whole merged model) as the only layer of the base, with
    /// <paramref name="overlays"/> (overlay documents, in order) and, when given, <paramref name="overlayTail"/> as the cli layer
    /// re-applied over them.
    /// </summary>
    /// <exception cref="CommandFailedException">The model or an overlay is invalid.</exception>
    public static OverlaySelector LoadRun(string layerName, JsonObject effectiveModel, IReadOnlyList<JsonObject> overlays, JsonObject? overlayTail)
    {
        EffectiveModel model = LoadMerged(layerName, effectiveModel);
        try
        {
            return OverlaySelector.Create(
                model,
                [.. overlays.Select(Overlay.FromDocument)],
                overlayTail is { } tail ? new ModelLayer(CliModelLayer.LayerName, tail) : null);
        }
        catch (ModelValidationException exception)
        {
            throw Invalid(overlays.Count == 0 ? EngineRejects : OverlaysRejected, exception);
        }
    }

    /// <summary>Loads <paramref name="merged"/> (a whole merged model, such as a plan's) as the only layer.</summary>
    /// <exception cref="CommandFailedException">The model is invalid.</exception>
    public static EffectiveModel LoadMerged(string layerName, JsonObject merged)
    {
        try
        {
            return ModelLoader.Load([new ModelLayer(layerName, merged)]);
        }
        catch (ModelValidationException exception)
        {
            throw Invalid($"Could not load the {layerName} model", exception);
        }
    }

    /// <exception cref="CommandFailedException">The engine rejects the model (for example, a missing canonical).</exception>
    public static CohortEngine CreateEngine(EffectiveModel model, ulong seed)
    {
        try
        {
            return CohortEngine.Create(model, new EngineOptions(seed));
        }
        catch (ModelValidationException exception)
        {
            throw Invalid(EngineRejects, exception);
        }
    }

    /// <summary>Builds an engine for a run model; the selector has already built (and so checked) every combination's providers.</summary>
    public static CohortEngine CreateEngine(OverlaySelector run, ulong seed) => CohortEngine.Create(run, new EngineOptions(seed));

    private static CommandFailedException Invalid(string context, ModelValidationException exception) =>
        new(ExitCodes.Error, $"{context}: {string.Join("; ", exception.Errors)}");
}
