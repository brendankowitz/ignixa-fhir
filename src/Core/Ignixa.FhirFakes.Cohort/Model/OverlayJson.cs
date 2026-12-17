// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Typed reads of an overlay document that record a <see cref="ModelError"/> at the element's JSONPath instead of
/// throwing, so one parse reports every problem. Each read returns null (or false) after recording an error.
/// </summary>
internal static class OverlayJson
{
    /// <summary>Reads an object whose keys must all be in <paramref name="known"/>; an unknown key is an error at its own path.</summary>
    public static JsonObject? Object(JsonNode? node, string path, IReadOnlyList<string> known, List<ModelError> errors)
    {
        if (node is not JsonObject value)
        {
            errors.Add(new ModelError(path, "must be an object."));
            return null;
        }

        foreach ((string name, _) in value)
        {
            if (!known.Contains(name, StringComparer.Ordinal))
            {
                errors.Add(new ModelError(ModelPath.Property(path, name), $"is not a known key; expected one of: {string.Join(", ", known)}."));
            }
        }

        return value;
    }

    /// <summary>
    /// The member <paramref name="name"/> of the object at <paramref name="parentPath"/>; null, after recording "is required"
    /// at the member's path, when it is absent or JSON null.
    /// </summary>
    public static JsonNode? Required(JsonObject parent, string name, string parentPath, List<ModelError> errors)
    {
        if (parent.TryGetPropertyValue(name, out JsonNode? node) && node is not null)
        {
            return node;
        }

        errors.Add(new ModelError(ModelPath.Property(parentPath, name), "is required."));
        return null;
    }

    public static string? String(JsonNode? node, string path, List<ModelError> errors)
    {
        if (node is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() is { Length: > 0 } text)
        {
            return text;
        }

        errors.Add(new ModelError(path, "must be a non-empty string."));
        return null;
    }

    public static double? Number(JsonNode? node, string path, List<ModelError> errors)
    {
        if (node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.GetValue<double>() is var number && double.IsFinite(number))
        {
            return number;
        }

        errors.Add(new ModelError(path, "must be a finite number."));
        return null;
    }

    public static bool? Boolean(JsonNode? node, string path, List<ModelError> errors)
    {
        if (node is JsonValue value && value.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
        {
            return value.GetValue<bool>();
        }

        errors.Add(new ModelError(path, "must be true or false."));
        return null;
    }

    /// <summary>Reads a whole number in [<paramref name="min"/>, <paramref name="max"/>].</summary>
    public static int? Integer(JsonNode? node, string path, int min, int max, List<ModelError> errors)
    {
        if (node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue(out int number) && number >= min && number <= max)
        {
            return number;
        }

        errors.Add(new ModelError(path, $"must be a whole number from {min} to {max}."));
        return null;
    }
}
