// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// The overlays of a run: which patients each selects, and the model a patient selected by a given set of
/// overlays is generated from. Immutable and safe to share across threads.
/// </summary>
/// <remarks>
/// <para>
/// Layers apply in this order, last wins: the shipped default model, <c>--model</c>, the overlays (in the order given), then
/// the <c>cli</c> layer (<paramref name="tail"/> of <see cref="Create"/>). The base model, which already holds the cli
/// layer, generates every patient's skeleton and every unselected patient; a patient selected by overlays O1..Ok is generated
/// from <c>base ⊕ O1.patch ⊕ … ⊕ Ok.patch ⊕ cli</c>, which equals <c>default ⊕ model ⊕ O1.patch ⊕ … ⊕ Ok.patch ⊕ cli</c>
/// because merging a patch again after later patches restores exactly what it set.
/// </para>
/// <para>
/// Selection is <c>applies.when(skeleton) ∧ u &lt; applies.fraction</c>, where <c>u</c> is a stateless hash of
/// (seed, patient index, overlay name) in a hash domain of its own: it consumes no provider draw and does not depend on the
/// other overlays given or their order. The model and providers of every one of the 2^n − 1 overlay combinations are built
/// and validated here, eagerly and once per run (engines share them), so a combination that yields an invalid model, or a
/// lab item its episode trajectories would scale past what its decimals can write, fails before anything is generated;
/// with at most <see cref="MaxOverlays"/> overlays that is at most 63 combinations.
/// </para>
/// </remarks>
internal sealed class OverlaySelector
{
    /// <summary>The most overlays a run may apply.</summary>
    public const int MaxOverlays = 6;

    // Separates overlay selection draws from every other StableHash use.
    private const ulong SelectionDomain = 0x636F686F72746F76UL;
    private const double TwoToMinus53 = 1.0 / 9007199254740992.0;

    private readonly ulong[] _nameKeys;
    private readonly EffectiveModel[] _models;
    private readonly IReadOnlyList<ICohortProvider>[] _providers;

    private OverlaySelector(IReadOnlyList<Overlay> overlays, ModelLayer? tail, string hash, EffectiveModel[] models, IReadOnlyList<ICohortProvider>[] providers)
    {
        Overlays = overlays;
        Tail = tail;
        Hash = hash;
        _models = models;
        _providers = providers;
        _nameKeys = [.. overlays.Select(overlay => StableHash.Hash64(overlay.Name, SelectionDomain))];
    }

    /// <summary>The base model: every skeleton, every unselected patient and every facility's reference data come from it.</summary>
    public EffectiveModel Base => _models[0];

    /// <summary>The overlays, in the order their patches apply; bit <c>i</c> of a selection mask is overlay <c>i</c>.</summary>
    public IReadOnlyList<Overlay> Overlays { get; }

    /// <summary>The cli layer, re-applied over every overlay combination so it wins over overlay patches; null for none.</summary>
    public ModelLayer? Tail { get; }

    /// <summary>
    /// Identifies everything the run's output depends on in the model: the base model's hash without overlays (so runs
    /// without overlays keep their hash), else <see cref="RunHash"/> of the base model, the overlays and the cli layer.
    /// </summary>
    public string Hash { get; }

    /// <summary>
    /// Builds the selector of <paramref name="overlays"/> over <paramref name="baseModel"/> (which must already include
    /// <paramref name="tail"/>, when given), validating every overlay combination's model and episodes.
    /// </summary>
    /// <exception cref="ModelValidationException">More than <see cref="MaxOverlays"/> overlays, two share a name, a
    /// <c>losBin</c> predicate names no bin, an episode names a lab item or condition the patched model lacks, an episode
    /// trajectory scales a lab item past what its decimals can write, or a combination's model is invalid; every problem
    /// found is reported, each message naming its overlays.</exception>
    public static OverlaySelector Create(EffectiveModel baseModel, IReadOnlyList<Overlay> overlays, ModelLayer? tail)
    {
        ArgumentNullException.ThrowIfNull(baseModel);
        ArgumentNullException.ThrowIfNull(overlays);
        if (overlays.Count == 0)
        {
            return new OverlaySelector([], tail, baseModel.Hash, [baseModel], [ProviderCatalog.CreateDefault(baseModel)]);
        }

        List<ModelError> errors = [];
        CheckOverlays(baseModel, overlays, errors);
        if (errors.Count > 0)
        {
            throw new ModelValidationException(errors);
        }

        int combinations = 1 << overlays.Count;
        var models = new EffectiveModel[combinations];
        var providers = new IReadOnlyList<ICohortProvider>[combinations];
        models[0] = baseModel;
        providers[0] = ProviderCatalog.CreateDefault(baseModel);
        JsonObject baseMerged = baseModel.Merged;
        HashSet<string> reported = new(StringComparer.Ordinal);
        for (int mask = 1; mask < combinations; mask++)
        {
            Overlay[] applied = [.. overlays.Where((_, i) => (mask & (1 << i)) != 0)];
            string names = string.Join(", ", applied.Select(overlay => overlay.Name));
            List<ModelLayer> layers = [new ModelLayer("base", baseMerged), .. applied.Select(overlay => new ModelLayer(overlay.Name, overlay.Patch))];
            if (tail is not null)
            {
                layers.Add(tail);
            }

            try
            {
                models[mask] = ModelLoader.Load(layers);
                if (CheckEpisodes(applied, models[mask].Model, names, reported, errors)
                    && CheckTrajectoryBounds(applied, models[mask].Model, names, reported, errors))
                {
                    providers[mask] = ProviderCatalog.CreateDefault(models[mask], [.. applied.SelectMany(overlay => overlay.Episodes)]);
                }
            }
            catch (ModelValidationException exception)
            {
                errors.AddRange(exception.Errors.Select(error => error with { Message = $"With overlays {names} applied: {error.Message}" }));
            }
        }

        if (errors.Count > 0)
        {
            throw new ModelValidationException(errors);
        }

        string hash = RunHash(baseMerged, [.. overlays.Select(overlay => overlay.Document)], tail?.Patch);
        return new OverlaySelector([.. overlays], tail, hash, models, providers);
    }

    /// <summary>
    /// The hash identifying a run's model inputs: <see cref="ModelHasher.Hash"/> of <paramref name="baseMerged"/> alone without
    /// overlays, else of <c>{ effectiveModel, overlays, overlayTail? }</c> (canonical, so key order and number spelling do not
    /// matter). Plans and manifests record it as the model hash.
    /// </summary>
    public static string RunHash(JsonObject baseMerged, IReadOnlyList<JsonObject> overlayDocuments, JsonObject? tail)
    {
        ArgumentNullException.ThrowIfNull(baseMerged);
        ArgumentNullException.ThrowIfNull(overlayDocuments);
        if (overlayDocuments.Count == 0)
        {
            return ModelHasher.Hash(baseMerged);
        }

        JsonObject run = new()
        {
            ["effectiveModel"] = baseMerged.DeepClone(),
            ["overlays"] = new JsonArray([.. overlayDocuments.Select(document => document.DeepClone())]),
        };
        if (tail is not null)
        {
            run["overlayTail"] = tail.DeepClone();
        }

        return ModelHasher.Hash(run);
    }

    /// <summary>
    /// The selection mask of <paramref name="skeleton"/>'s patient under <paramref name="seed"/>: bit <c>i</c> set when overlay
    /// <c>i</c> selects the patient. 0 (the base model) without overlays.
    /// </summary>
    public int Select(ulong seed, PatientSkeleton skeleton)
    {
        int mask = 0;
        for (int i = 0; i < _nameKeys.Length; i++)
        {
            OverlayApplies applies = Overlays[i].Applies;
            if (applies.Matches(skeleton) && Draw(seed, skeleton.PatientIndex, _nameKeys[i]) < applies.Fraction)
            {
                mask |= 1 << i;
            }
        }

        return mask;
    }

    /// <summary>The model patients with selection <paramref name="mask"/> are generated from; <see cref="Base"/> for 0.</summary>
    public EffectiveModel ModelFor(int mask) => _models[mask];

    /// <summary>
    /// The providers that generate patients with selection <paramref name="mask"/>: built from <see cref="ModelFor"/> with the
    /// episodes of the overlays in the mask. Immutable and shared by every engine of the run.
    /// </summary>
    public IReadOnlyList<ICohortProvider> ProvidersFor(int mask) => _providers[mask];

    private static double Draw(ulong seed, long patientIndex, ulong nameKey)
    {
        ulong h = StableHash.Mix(seed ^ nameKey);
        h = StableHash.Mix(h ^ unchecked((ulong)patientIndex));
        return (h >> 11) * TwoToMinus53;
    }

    private static void CheckOverlays(EffectiveModel baseModel, IReadOnlyList<Overlay> overlays, List<ModelError> errors)
    {
        if (overlays.Count > MaxOverlays)
        {
            errors.Add(new ModelError(ModelPath.Root, $"A run applies at most {MaxOverlays} overlays; {overlays.Count} were given."));
        }

        foreach (IGrouping<string, Overlay> repeated in overlays.GroupBy(overlay => overlay.Name, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            errors.Add(new ModelError("$.name", $"Overlay '{repeated.Key}' is given {repeated.Count()} times; overlay names must be unique within a run."));
        }

        foreach (Overlay overlay in overlays)
        {
            if (overlay.Applies.LosBin is { } bin && !baseModel.Model.Topology.LosBins.ContainsKey(bin))
            {
                errors.Add(new ModelError(
                    ModelPath.Property("$.applies.when", OverlayApplies.LosBinKey),
                    $"Overlay '{overlay.Name}': '{bin}' is not a topology.losBins bin; the bins are: {string.Join(", ", baseModel.Model.Topology.LosBins.Keys)}."));
            }
        }
    }

    /// <summary>
    /// Checks the episodes of <paramref name="applied"/> against their combination's <paramref name="model"/>, reporting each
    /// problem once (for the first combination that shows it). Returns whether every episode fits.
    /// </summary>
    private static bool CheckEpisodes(Overlay[] applied, CohortModel model, string names, HashSet<string> reported, List<ModelError> errors)
    {
        bool fits = true;
        foreach (Overlay overlay in applied)
        {
            foreach (Episode episode in overlay.Episodes)
            {
                string path = ModelPath.Index("$.episodes", episode.Index);
                if (episode.Display is null && !model.Items.Diagnosis.ContainsKey(episode.Condition))
                {
                    fits = false;
                    Report(
                        overlay,
                        ModelPath.Property(path, "condition"),
                        $"Overlay '{overlay.Name}' (with overlays {names} applied): '{episode.Condition}' is not in items.diagnosis; add it there or give the episode a display.");
                }

                for (int i = 0; i < episode.Labs.Count; i++)
                {
                    if (!model.Items.Lab.ContainsKey(episode.Labs[i].Item))
                    {
                        fits = false;
                        Report(
                            overlay,
                            ModelPath.Property(ModelPath.Index(ModelPath.Property(path, "labs"), i), "item"),
                            $"Overlay '{overlay.Name}' (with overlays {names} applied): '{episode.Labs[i].Item}' is not in items.lab.");
                    }
                }
            }
        }

        return fits;

        void Report(Overlay overlay, string path, string message)
        {
            if (reported.Add($"{overlay.Name}|{path}"))
            {
                errors.Add(new ModelError(path, message));
            }
        }
    }

    /// <summary>
    /// Checks that every lab item the episodes of <paramref name="applied"/> modulate can still be written at its decimals
    /// once modulated: its value distribution's extrema, rounded to the item's decimals as drawn, times the lowest and the
    /// highest composed factor (the product over the item's trajectories of each one's lowest and highest factor, 1 and its
    /// peak ratio), rounded again as <c>LabsProvider</c> does. The bound holds even when every peak coincides. Each item is
    /// reported once per set of overlays that modulate it, at the item's values in the combination's model. Returns whether
    /// every item fits.
    /// </summary>
    private static bool CheckTrajectoryBounds(Overlay[] applied, CohortModel model, string names, HashSet<string> reported, List<ModelError> errors)
    {
        bool fits = true;
        IEnumerable<IGrouping<string, (Overlay Overlay, EpisodeLab Lab)>> modulated = applied
            .SelectMany(overlay => overlay.Episodes.SelectMany(episode => episode.Labs.Select(lab => (Overlay: overlay, Lab: lab))))
            .GroupBy(pair => pair.Lab.Item, StringComparer.Ordinal);
        foreach (IGrouping<string, (Overlay Overlay, EpisodeLab Lab)> item in modulated)
        {
            ItemSpec spec = model.Items.Lab[item.Key];
            byte scale = (byte)spec.Decimals;
            double lowestFactor = 1;
            double highestFactor = 1;
            foreach ((_, EpisodeLab lab) in item)
            {
                lowestFactor *= Math.Min(1, lab.PeakRatio);
                highestFactor *= Math.Max(1, lab.PeakRatio);
            }

            // The validated model guarantees both extrema round at the item's decimals.
            ScaledDecimal.TryRound(ModelValidator.Lowest(spec.Values), scale, out ScaledDecimal lowest);
            ScaledDecimal.TryRound(ModelValidator.Highest(spec.Values), scale, out ScaledDecimal highest);
            double[] corners =
            [
                lowest.ToDouble() * lowestFactor, lowest.ToDouble() * highestFactor,
                highest.ToDouble() * lowestFactor, highest.ToDouble() * highestFactor,
            ];
            foreach (double corner in corners)
            {
                if (ScaledDecimal.TryRound(corner, scale, out _))
                {
                    continue;
                }

                fits = false;
                string modulating = string.Join(", ", item.Select(pair => pair.Overlay.Name).Distinct(StringComparer.Ordinal));
                string path = ModelPath.Property("$.items.lab", item.Key) + ".values";
                if (reported.Add($"{modulating}|{path}"))
                {
                    errors.Add(new ModelError(
                        path,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"With overlays {names} applied, the episode trajectories of {modulating} scale items.lab '{item.Key}' by {lowestFactor} to {highestFactor}: {corner} cannot be written with {scale} decimals; lower its decimals, its values or the peakRatio.")));
                }

                break;
            }
        }

        return fits;
    }
}
