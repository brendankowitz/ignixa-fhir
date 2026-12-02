// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Verification;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Turns a learned layer (<see cref="ModelLearner.Complete"/>) into a layer relative to a base model whose learned keyed
/// maps replace the base's rather than merging into them, and which still loads over the base.
/// </summary>
/// <remarks>
/// <para>Merge patches union keyed maps, so a code the corpus lacks would keep the base's entry. Here every learned map
/// that stands for the whole corpus gets an explicit <c>null</c> for each base member it lacks
/// (<see cref="JsonMergePatch.AddDeletions"/>): every <c>items.&lt;catalog&gt;</c> the layer has, every <c>weights</c>
/// object (categorical weights), and <c>support</c>, so the base's provenance is not carried into a learned model; only
/// <c>support.verification</c>, the base's verification thresholds, is kept.</para>
/// <para>Replacing catalogs can orphan what the base model links to them, so the merged result is reconciled: a panel
/// keeps only items of the merged lab catalog (its correlation matrix cut to theirs, which stays positive definite) and
/// is removed when none is left; a baseline whose code is in no merged measured catalog is removed; a compound with an
/// ingredient missing from the merged formulary, or whose own <c>code</c> the merged formulary has as a drug, is removed.
/// Every reconciliation is reported by JSONPath.</para>
/// </remarks>
internal static class LearnedLayer
{
    private const string Items = "items";
    private const string Panels = "panels";
    private const string Baselines = "baselines";
    private const string Weights = "weights";

    /// <summary>
    /// Returns the layer that, merged over <paramref name="baseModel"/>, gives the learned model with replaced catalogs
    /// and reconciled links, and the JSONPaths reconciliation changed. Neither input is changed.
    /// </summary>
    /// <param name="baseModel">The merged base model the layer is meant for, such as the shipped default.</param>
    /// <param name="learned">The learned layer.</param>
    public static (JsonObject Layer, IReadOnlyList<string> Reconciled) RelativeTo(JsonObject baseModel, JsonObject learned)
    {
        ArgumentNullException.ThrowIfNull(baseModel);
        ArgumentNullException.ThrowIfNull(learned);
        var layer = (JsonObject)learned.DeepClone();
        if (layer[Items] is JsonObject items && baseModel[Items] is JsonObject baseItems)
        {
            foreach ((string catalog, JsonNode? entries) in items)
            {
                if (entries is JsonObject learnedCatalog && baseItems[catalog] is JsonObject baseCatalog)
                {
                    JsonMergePatch.AddDeletions(learnedCatalog, baseCatalog);
                }
            }
        }

        ReplaceWeights(layer, baseModel);
        if (layer[SectionSupport.SupportProperty] is JsonObject support && baseModel[SectionSupport.SupportProperty] is JsonObject baseSupport)
        {
            JsonMergePatch.AddDeletions(support, baseSupport);

            // The base's verification thresholds are model data, not provenance: a learned model is verified by them too.
            if (support.TryGetPropertyValue(VerificationThresholds.SupportProperty, out JsonNode? thresholds) && thresholds is null)
            {
                support.Remove(VerificationThresholds.SupportProperty);
            }
        }

        List<string> reconciled = [];
        JsonObject merged = JsonMergePatch.Apply(baseModel, layer);
        ReconcilePanels(layer, merged, reconciled);
        ReconcileBaselines(layer, merged, reconciled);
        ReconcileCompounds(layer, merged, reconciled);
        return (layer, reconciled);
    }

    // Every 'weights' object of the layer replaces the base's object at the same path.
    private static void ReplaceWeights(JsonObject layer, JsonObject baseObject)
    {
        foreach ((string name, JsonNode? value) in layer)
        {
            if (value is not JsonObject layerChild || baseObject[name] is not JsonObject baseChild)
            {
                continue;
            }

            if (name == Weights)
            {
                JsonMergePatch.AddDeletions(layerChild, baseChild);
            }
            else
            {
                ReplaceWeights(layerChild, baseChild);
            }
        }
    }

    private static void ReconcilePanels(JsonObject layer, JsonObject merged, List<string> reconciled)
    {
        if (merged[Panels] is not JsonObject panels)
        {
            return;
        }

        HashSet<string> labs = Codes(merged, "lab");
        foreach ((string name, JsonNode? node) in panels)
        {
            if (node is not JsonObject panel || panel["items"] is not JsonArray items)
            {
                continue;
            }

            string[] codes = [.. items.Select(item => item?.GetValueKind() == JsonValueKind.String ? item.GetValue<string>() : string.Empty)];
            int[] kept = [.. Enumerable.Range(0, codes.Length).Where(i => labs.Contains(codes[i]))];
            if (kept.Length == codes.Length)
            {
                continue;
            }

            string path = ModelPath.Property("$.panels", name);
            if (kept.Length == 0)
            {
                Child(layer, Panels)[name] = null;
                reconciled.Add(path);
                continue;
            }

            JsonObject layerPanel = Child(Child(layer, Panels), name);
            layerPanel["items"] = new JsonArray([.. kept.Select(i => (JsonNode)codes[i])]);
            reconciled.Add($"{path}.items");
            if (panel["correlation"] is JsonArray correlation)
            {
                layerPanel["correlation"] = new JsonArray([.. kept.Select(i => (JsonNode)new JsonArray([.. kept.Select(j => correlation[i]?[j]?.DeepClone())]))]);
            }
        }
    }

    private static void ReconcileBaselines(JsonObject layer, JsonObject merged, List<string> reconciled)
    {
        if (merged[Baselines] is not JsonObject baselines)
        {
            return;
        }

        HashSet<string> measured = [.. ItemAnalyzer.MeasuredCatalogs.SelectMany(catalog => Codes(merged, catalog.Name))];
        foreach ((string code, _) in baselines)
        {
            if (!measured.Contains(code))
            {
                Child(layer, Baselines)[code] = null;
                reconciled.Add(ModelPath.Property("$.baselines", code));
            }
        }
    }

    private static void ReconcileCompounds(JsonObject layer, JsonObject merged, List<string> reconciled)
    {
        if (merged[Items]?["compound"] is not JsonObject compounds)
        {
            return;
        }

        HashSet<string> drugs = Codes(merged, "drug");
        foreach ((string name, JsonNode? compound) in compounds)
        {
            bool complete = compound?["ingredients"] is JsonArray ingredients
                && ingredients.All(code => code?.GetValueKind() == JsonValueKind.String && drugs.Contains(code.GetValue<string>()));

            // A corpus coding the combination inline learns its code as a drug, which then stands for the compound.
            bool superseded = compound?["code"] is JsonValue code && code.GetValueKind() == JsonValueKind.String && drugs.Contains(code.GetValue<string>());
            if (!complete || superseded)
            {
                Child(Child(layer, Items), "compound")[name] = null;
                reconciled.Add(ModelPath.Property("$.items.compound", name));
            }
        }
    }

    private static HashSet<string> Codes(JsonObject merged, string catalog) =>
        merged[Items]?[catalog] is JsonObject entries ? [.. entries.Select(entry => entry.Key)] : [];

    // The object at layer[name], created when absent.
    private static JsonObject Child(JsonObject parent, string name)
    {
        if (parent[name] is JsonObject child)
        {
            return child;
        }

        child = [];
        parent[name] = child;
        return child;
    }
}
