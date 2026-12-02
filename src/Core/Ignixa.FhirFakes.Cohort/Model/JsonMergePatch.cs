// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// RFC 7396 JSON Merge Patch: objects merge key by key, <c>null</c> deletes a key, and every other
/// value (arrays included) replaces the target wholesale. Because a merged object never keeps a
/// patch's nulls, merging any layer onto <c>{}</c> also normalizes it.
/// </summary>
internal static class JsonMergePatch
{
    /// <summary>
    /// Returns <paramref name="target"/> patched by <paramref name="patch"/> as a new tree; neither input is changed
    /// and the result shares no nodes with them.
    /// </summary>
    public static JsonObject Apply(JsonObject target, JsonObject patch)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(patch);
        var result = (JsonObject)target.DeepClone();
        MergeInto(result, patch);
        return result;
    }

    /// <summary>
    /// Adds to <paramref name="layer"/> an explicit <c>null</c> for every member of <paramref name="baseline"/> it lacks,
    /// recursively through objects present in both, so that <paramref name="layer"/> merged over
    /// <paramref name="baseline"/> yields exactly <paramref name="layer"/> without its nulls (arrays and scalars replace,
    /// objects merge, the nulls delete). Mutates <paramref name="layer"/> only.
    /// </summary>
    public static void AddDeletions(JsonObject layer, JsonObject baseline)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(baseline);
        foreach ((string name, JsonNode? baselineValue) in baseline)
        {
            if (!layer.TryGetPropertyValue(name, out JsonNode? value))
            {
                layer[name] = null;
            }
            else if (value is JsonObject layerObject && baselineValue is JsonObject baselineObject)
            {
                AddDeletions(layerObject, baselineObject);
            }
        }
    }

    private static void MergeInto(JsonObject target, JsonObject patch)
    {
        foreach ((string name, JsonNode? value) in patch)
        {
            if (value is null || value.GetValueKind() == JsonValueKind.Null)
            {
                target.Remove(name);
            }
            else if (value is JsonObject patchObject)
            {
                if (target[name] is not JsonObject targetObject)
                {
                    targetObject = [];
                    target[name] = targetObject;
                }

                MergeInto(targetObject, patchObject);
            }
            else
            {
                target[name] = value.DeepClone();
            }
        }
    }
}
