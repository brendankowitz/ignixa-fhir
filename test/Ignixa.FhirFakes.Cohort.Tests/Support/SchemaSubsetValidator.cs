// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>
/// Validates a JSON instance against the subset of JSON Schema 2020-12 that <c>cohort-model.schema.json</c> uses:
/// local <c>$ref</c>, <c>type</c>, <c>const</c>, <c>enum</c>, <c>oneOf</c>, object keywords (<c>required</c>,
/// <c>properties</c>, <c>additionalProperties</c>, <c>propertyNames</c>, <c>minProperties</c>), array keywords
/// (<c>items</c>, <c>minItems</c>, <c>uniqueItems</c>), numeric bounds and <c>minLength</c>. Annotations
/// (<c>description</c>, <c>default</c>, <c>format</c>, ...) are ignored. Any other keyword throws, so the schema can
/// never use a keyword this walker silently skips.
/// </summary>
internal static class SchemaSubsetValidator
{
    private const string DefsPrefix = "#/$defs/";

    private static readonly HashSet<string> Annotations = new(StringComparer.Ordinal)
    {
        "$schema", "$id", "$defs", "title", "description", "default", "format",
    };

    /// <summary>Returns every violation as <c>path: message</c>; empty when <paramref name="instance"/> is valid.</summary>
    public static IReadOnlyList<string> Validate(JsonObject schemaRoot, JsonNode? instance) => Errors(schemaRoot, schemaRoot, instance, "$");

    private static List<string> Errors(JsonObject root, JsonObject schema, JsonNode? instance, string path)
    {
        var errors = new List<string>();
        Validate(root, schema, instance, path, errors);
        return errors;
    }

    private static void Validate(JsonObject root, JsonObject schema, JsonNode? instance, string path, List<string> errors)
    {
        foreach ((string keyword, JsonNode? value) in schema)
        {
            if (Annotations.Contains(keyword))
            {
                continue;
            }

            switch (keyword)
            {
                case "$ref":
                    Validate(root, Resolve(root, value!.GetValue<string>()), instance, path, errors);
                    break;
                case "type":
                    string[] types = value is JsonArray array ? [.. array.Select(t => t!.GetValue<string>())] : [value!.GetValue<string>()];
                    if (!types.Any(type => HasType(instance, type)))
                    {
                        errors.Add($"{path}: expected {string.Join(" or ", types)}, found {Kind(instance)}");
                    }

                    break;
                case "const":
                    if (!JsonNode.DeepEquals(value, instance))
                    {
                        errors.Add($"{path}: expected {value!.ToJsonString()}");
                    }

                    break;
                case "enum":
                    if (!value!.AsArray().Any(option => JsonNode.DeepEquals(option, instance)))
                    {
                        errors.Add($"{path}: {instance?.ToJsonString()} is not one of {value.ToJsonString()}");
                    }

                    break;
                case "oneOf":
                    int matches = value!.AsArray().Count(option => Errors(root, option!.AsObject(), instance, path).Count == 0);
                    if (matches != 1)
                    {
                        errors.Add($"{path}: matches {matches} oneOf alternatives, expected exactly 1");
                    }

                    break;
                case "required" when instance is JsonObject obj:
                    foreach (JsonNode? name in value!.AsArray())
                    {
                        if (!obj.ContainsKey(name!.GetValue<string>()))
                        {
                            errors.Add($"{path}: missing required property '{name}'");
                        }
                    }

                    break;
                case "properties" when instance is JsonObject obj:
                    foreach ((string name, JsonNode? propertySchema) in value!.AsObject())
                    {
                        if (obj.TryGetPropertyValue(name, out JsonNode? child))
                        {
                            Validate(root, propertySchema!.AsObject(), child, $"{path}.{name}", errors);
                        }
                    }

                    break;
                case "additionalProperties" when instance is JsonObject obj:
                    JsonObject? declared = schema["properties"]?.AsObject();
                    foreach ((string name, JsonNode? child) in obj)
                    {
                        if (declared?.ContainsKey(name) == true)
                        {
                            continue;
                        }

                        if (value is JsonObject additional)
                        {
                            Validate(root, additional, child, $"{path}.{name}", errors);
                        }
                        else if (!value!.GetValue<bool>())
                        {
                            errors.Add($"{path}: property '{name}' is not allowed");
                        }
                    }

                    break;
                case "propertyNames" when instance is JsonObject obj:
                    foreach ((string name, _) in obj)
                    {
                        Validate(root, value!.AsObject(), JsonValue.Create(name), $"{path}.{name} (name)", errors);
                    }

                    break;
                case "minProperties" when instance is JsonObject obj:
                    if (obj.Count < value!.GetValue<int>())
                    {
                        errors.Add($"{path}: fewer than {value} properties");
                    }

                    break;
                case "items" when instance is JsonArray items:
                    for (int i = 0; i < items.Count; i++)
                    {
                        Validate(root, value!.AsObject(), items[i], $"{path}[{i}]", errors);
                    }

                    break;
                case "minItems" when instance is JsonArray items:
                    if (items.Count < value!.GetValue<int>())
                    {
                        errors.Add($"{path}: fewer than {value} items");
                    }

                    break;
                case "uniqueItems" when instance is JsonArray items:
                    if (value!.GetValue<bool>() && items.Select(item => item?.ToJsonString()).Distinct(StringComparer.Ordinal).Count() != items.Count)
                    {
                        errors.Add($"{path}: items are not unique");
                    }

                    break;
                case "pattern" when instance is JsonValue text && text.GetValueKind() == JsonValueKind.String:
                    if (!Regex.IsMatch(text.GetValue<string>(), value!.GetValue<string>(), RegexOptions.CultureInvariant))
                    {
                        errors.Add($"{path}: does not match {value}");
                    }

                    break;
                case "minLength" when instance is JsonValue text && text.GetValueKind() == JsonValueKind.String:
                    if (text.GetValue<string>().Length < value!.GetValue<int>())
                    {
                        errors.Add($"{path}: shorter than {value}");
                    }

                    break;
                case "minimum" or "maximum" or "exclusiveMinimum" or "exclusiveMaximum" when Number(instance) is { } number:
                    double bound = value!.GetValue<double>();
                    bool ok = keyword switch
                    {
                        "minimum" => number >= bound,
                        "maximum" => number <= bound,
                        "exclusiveMinimum" => number > bound,
                        _ => number < bound,
                    };
                    if (!ok)
                    {
                        errors.Add(string.Create(CultureInfo.InvariantCulture, $"{path}: {number} violates {keyword} {bound}"));
                    }

                    break;
                case "required" or "properties" or "additionalProperties" or "propertyNames" or "minProperties"
                    or "items" or "minItems" or "uniqueItems" or "pattern" or "minLength"
                    or "minimum" or "maximum" or "exclusiveMinimum" or "exclusiveMaximum":
                    // Applies only to other instance types.
                    break;
                default:
                    throw new NotSupportedException($"Schema keyword '{keyword}' at {path} is outside the validated subset.");
            }
        }
    }

    private static JsonObject Resolve(JsonObject root, string reference) =>
        reference.StartsWith(DefsPrefix, StringComparison.Ordinal) && root["$defs"]?[reference[DefsPrefix.Length..]] is JsonObject target
            ? target
            : throw new NotSupportedException($"Unresolvable $ref '{reference}'.");

    private static bool HasType(JsonNode? instance, string type) => type switch
    {
        "object" => instance is JsonObject,
        "array" => instance is JsonArray,
        "null" => instance is null,
        "string" => instance is JsonValue v && v.GetValueKind() == JsonValueKind.String,
        "boolean" => instance is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        "number" => Number(instance) is not null,
        "integer" => Number(instance) is { } n && n == Math.Floor(n),
        _ => throw new NotSupportedException($"Schema type '{type}' is outside the validated subset."),
    };

    private static double? Number(JsonNode? instance) =>
        instance is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<double>() : null;

    private static string Kind(JsonNode? instance) => instance is null ? "null" : instance.GetValueKind().ToString();
}
