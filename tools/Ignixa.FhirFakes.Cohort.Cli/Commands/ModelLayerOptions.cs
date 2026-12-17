// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.CommandLine.Parsing;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// The options every model-reading command shares: <c>--model</c>, the flags of the <c>cli</c> layer
/// (<c>--set</c>, <c>--density</c>, <c>--fidelity</c>, <c>--messiness</c>) and, for commands that take them, <c>--overlay</c>.
/// Layers apply in this order, last wins: the shipped default model, the <c>--model</c> file, the overlays (in the order
/// given, each only for the patients it selects), then the <c>cli</c> layer, whose flags apply in the order given.
/// </summary>
/// <param name="overlays">Whether the command takes <c>--overlay</c>: commands that generate or reproduce a run do.</param>
internal sealed class ModelLayerOptions(bool overlays = false)
{
    private readonly Option<string[]>? _overlay = overlays
        ? new(OverlayFlag)
        {
            Description = $"Apply an overlay to the patients it selects (repeatable; patches apply in the order given, under the cli layer flags): " +
                $"a shipped overlay ({string.Join(", ", Overlay.EmbeddedNames)}) or an overlay JSON file (a value holding a path separator or " +
                $"ending in .json). At most {OverlaySelector.MaxOverlays}",
        }
        : null;

    private readonly Option<string[]> _set = new(CliModelLayer.SetFlag)
    {
        Description = "Set a model value, as path=json (repeatable). The path is dotted, with keys that hold dots or other special " +
            "characters in quoted brackets: items.diagnosis['A41.9'].weight=0. The value is JSON: numbers, \"strings\", objects " +
            "(merged member by member) and null (deletes the member)",
    };

    private readonly Option<string[]> _density = new(CliModelLayer.DensityFlag)
    {
        Description = $"Scale a volume group's counts, as group=factor (repeatable); sets volumes.<group>.density. Groups: " +
            $"{string.Join(", ", ModelValidator.DensityGroups)}. Counts round per stay, so the dial is not linear everywhere: a group " +
            "of one event per visit (edTriage) emits nothing below 0.5, and diagnosis and edDiagnosis, whose codes are distinct " +
            "within an encounter, saturate above 1 at the number of diagnosis codes",
    };

    private readonly Option<string[]> _fidelity = new(CliModelLayer.FidelityFlag)
    {
        Description = $"Set a provider's fidelity tier, as provider=tier (repeatable). Providers: {string.Join(", ", ModelValidator.FidelityProviders)}; " +
            $"tiers: {string.Join(", ", FidelitySection.Tiers)}",
    };

    private readonly Option<string[]> _messiness = new(CliModelLayer.MessinessFlag)
    {
        Description = "Multiply every fault rate by this scale; sets messiness.scale (0 is a clean run; the last one given wins)",
    };

    /// <summary>The model layer file merged over the shipped default model.</summary>
    public Option<FileInfo?> Model { get; } = new("--model") { Description = "Model layer (a JSON merge patch) applied over the shipped default model" };

    public const string OverlayFlag = "--overlay";

    /// <summary>The <c>cli</c> layer flags, as written on the command line, for messages.</summary>
    public static string CliFlagList => $"{CliModelLayer.SetFlag}, {CliModelLayer.DensityFlag}, {CliModelLayer.FidelityFlag} or {CliModelLayer.MessinessFlag}";

    public void AddTo(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);
        command.Options.Add(Model);
        command.Options.Add(_set);
        command.Options.Add(_density);
        command.Options.Add(_fidelity);
        command.Options.Add(_messiness);
        if (_overlay is not null)
        {
            command.Options.Add(_overlay);
        }
    }

    /// <summary>The <c>--overlay</c> values in the order given; empty when none is given or the command takes none.</summary>
    public IReadOnlyList<string> Overlays(ParseResult parseResult) => _overlay is null ? [] : parseResult.GetValue(_overlay) ?? [];

    /// <summary>The <c>--model</c> file, or <see langword="null"/> when not given.</summary>
    public FileInfo? ModelFile(ParseResult parseResult) => parseResult.GetValue(Model);

    /// <summary>The <c>cli</c> layer built from the flags in the order given, or <see langword="null"/> when none is given.</summary>
    /// <exception cref="CommandFailedException">A flag is malformed.</exception>
    public ModelLayer? CliLayer(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);
        return CliModelLayer.Build(FlagsInOrder(parseResult));
    }

    /// <summary>Loads the effective model of the given layers.</summary>
    /// <exception cref="CommandFailedException">A flag is malformed, the file cannot be read, or the model is invalid.</exception>
    public Task<EffectiveModel> LoadAsync(ParseResult parseResult, CancellationToken cancellationToken) =>
        ModelFiles.LoadAsync(ModelFile(parseResult), CliLayer(parseResult), cancellationToken);

    /// <summary>Loads the run model: the effective model of the layers, with the <c>--overlay</c> overlays over it.</summary>
    /// <exception cref="CommandFailedException">A flag is malformed, a file cannot be read, an overlay is unknown, or the
    /// model or an overlay is invalid.</exception>
    public Task<OverlaySelector> LoadRunAsync(ParseResult parseResult, CancellationToken cancellationToken) =>
        ModelFiles.LoadRunAsync(ModelFile(parseResult), CliLayer(parseResult), Overlays(parseResult), cancellationToken);

    /// <summary>
    /// The <c>cli</c> flags with their arguments, in command-line order across all four options, read from the token
    /// stream because each option's own values lose the interleaving.
    /// </summary>
    private List<(string Flag, string Argument)> FlagsInOrder(ParseResult parseResult)
    {
        Option[] flags = [_set, _density, _fidelity, _messiness];
        List<(string Flag, string Argument)> ordered = [];
        IReadOnlyList<Token> tokens = parseResult.Tokens;
        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i].Type == TokenType.Option
                && tokens[i + 1].Type == TokenType.Argument
                && flags.FirstOrDefault(flag => flag.Name == tokens[i].Value || flag.Aliases.Contains(tokens[i].Value)) is { } option)
            {
                ordered.Add((option.Name, tokens[i + 1].Value));
            }
        }

        // The walk assumes each occurrence carries exactly one argument token; anything else would be silently misread.
        int given = (parseResult.GetValue(_set)?.Length ?? 0) + (parseResult.GetValue(_density)?.Length ?? 0)
            + (parseResult.GetValue(_fidelity)?.Length ?? 0) + (parseResult.GetValue(_messiness)?.Length ?? 0);
        if (given != ordered.Count)
        {
            throw new InvalidOperationException($"Read {ordered.Count} model layer flags from the command line but the parser holds {given}.");
        }

        return ordered;
    }
}
