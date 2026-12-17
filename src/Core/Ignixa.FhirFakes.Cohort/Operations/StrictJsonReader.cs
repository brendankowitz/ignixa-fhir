// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// Strict reading of the run's own JSON documents (shard manifests, plans): exactly one top-level value, objects with
/// exactly the expected properties, no repeated property names, and typed values. Every failure is a
/// <see cref="FormatException"/> whose message starts with the document name and names the offending JSONPath.
/// </summary>
/// <param name="documentName">Starts every error message, e.g. <c>Shard manifest</c>.</param>
internal sealed class StrictJsonReader(string documentName)
{
    /// <summary>
    /// Parses <paramref name="json"/> as a single JSON value and reads it with <paramref name="read"/> while the
    /// document is alive; <paramref name="read"/> must copy out anything it keeps.
    /// </summary>
    /// <exception cref="FormatException">The bytes are not one JSON value, or <paramref name="read"/> rejected it.</exception>
    public T Parse<T>(ReadOnlySpan<byte> json, Func<JsonElement, T> read)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            using JsonDocument document = JsonDocument.ParseValue(ref reader);
            if (reader.Read())
            {
                throw new FormatException($"{documentName} has content after the top-level object.");
            }

            return read(document.RootElement);
        }
        catch (JsonException exception)
        {
            throw new FormatException($"{documentName} is not valid JSON: {exception.Message}", exception);
        }
    }

    /// <summary>Reads an object whose properties are exactly <paramref name="names"/>, each once, in any order.</summary>
    public Dictionary<string, JsonElement> ReadObject(JsonElement element, string path, string[] names) => ReadObject(element, path, names, []);

    /// <summary>
    /// Reads an object holding every one of <paramref name="names"/> and any of <paramref name="optionalNames"/>, each at
    /// most once, in any order, and nothing else.
    /// </summary>
    public Dictionary<string, JsonElement> ReadObject(JsonElement element, string path, string[] names, string[] optionalNames)
    {
        Dictionary<string, JsonElement> properties = ReadMap(element, path);
        foreach (string name in properties.Keys)
        {
            if (!names.Contains(name, StringComparer.Ordinal) && !optionalNames.Contains(name, StringComparer.Ordinal))
            {
                throw Invalid($"{path}.{name}", "is not a known property.");
            }
        }

        foreach (string name in names)
        {
            if (!properties.ContainsKey(name))
            {
                throw Invalid($"{path}.{name}", "is required.");
            }
        }

        return properties;
    }

    /// <summary>Reads an object's properties for lookup, rejecting repeated names (JsonDocument keeps both).</summary>
    public Dictionary<string, JsonElement> ReadMap(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(path, "must be an object.");
        }

        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!properties.TryAdd(property.Name, property.Value))
            {
                throw Invalid($"{path}.{property.Name}", "is repeated.");
            }
        }

        return properties;
    }

    public int ReadNonNegativeInt32(JsonElement element, string path) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int value) && value >= 0
            ? value
            : throw Invalid(path, "must be a non-negative 32-bit integer.");

    public long ReadNonNegativeInt64(JsonElement element, string path) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out long value) && value >= 0
            ? value
            : throw Invalid(path, "must be a non-negative 64-bit integer.");

    public ulong ReadUInt64(JsonElement element, string path) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetUInt64(out ulong value)
            ? value
            : throw Invalid(path, "must be an unsigned 64-bit integer.");

    public bool ReadBoolean(JsonElement element, string path) => element.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw Invalid(path, "must be a boolean."),
    };

    public string ReadNonEmptyString(JsonElement element, string path) =>
        element.ValueKind == JsonValueKind.String && element.GetString() is { Length: > 0 } value
            ? value
            : throw Invalid(path, "must be a non-empty string.");

    public FormatException Invalid(string path, string message) => new($"{documentName} {path} {message}");
}
