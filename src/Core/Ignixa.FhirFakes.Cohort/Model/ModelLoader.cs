// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Builds the effective cohort model: merges layers in order (RFC 7396, last wins), deserializes the
/// result once and validates it, reporting every problem found by JSONPath in one
/// <see cref="ModelValidationException"/>.
/// </summary>
public static class ModelLoader
{
    private const string DefaultModelResource = "Ignixa.FhirFakes.Cohort.Resources.default-model.json";

    private const string DefaultLayerName = "default";

    /// <summary>
    /// Loads the shipped default model as the only layer.
    /// </summary>
    /// <exception cref="ModelValidationException">The embedded model is invalid.</exception>
    public static EffectiveModel LoadDefault() => Load([ReadDefaultLayer()]);

    /// <summary>
    /// Reads the shipped default model as a layer, for callers that merge their own layers over it.
    /// </summary>
    internal static ModelLayer ReadDefaultLayer()
    {
        using Stream stream = typeof(ModelLoader).Assembly.GetManifestResourceStream(DefaultModelResource)
            ?? throw new InvalidOperationException($"Embedded resource {DefaultModelResource} is missing from the cohort library.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return ReadLayer(DefaultLayerName, bytes.GetBuffer().AsSpan(0, (int)bytes.Length));
    }

    /// <summary>
    /// Merges <paramref name="layers"/> in order onto an empty document, checks <c>modelVersion</c>, then
    /// deserializes and validates the result.
    /// </summary>
    /// <exception cref="ModelValidationException">The merged model is invalid; every error found is reported. An
    /// unsupported or missing <c>modelVersion</c> is reported alone, since the rest of the document cannot be read.</exception>
    public static EffectiveModel Load(IEnumerable<ModelLayer> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        JsonObject merged = [];
        foreach (ModelLayer layer in layers)
        {
            ArgumentNullException.ThrowIfNull(layer, nameof(layers));
            merged = JsonMergePatch.Apply(merged, layer.Patch);
        }

        if (ModelValidator.ValidateVersion(merged) is { } versionError)
        {
            throw new ModelValidationException([versionError]);
        }

        CohortModel model = Deserialize(merged);
        IReadOnlyList<ModelError> errors = ModelValidator.Validate(model);
        if (errors.Count > 0)
        {
            throw new ModelValidationException(errors);
        }

        return new EffectiveModel(model, merged, ModelHasher.Hash(merged));
    }

    /// <summary>
    /// Parses one layer from UTF-8 JSON (a leading byte order mark is ignored); the document must be an object
    /// with unique property names.
    /// </summary>
    /// <exception cref="ModelValidationException">The layer is not valid JSON, not an object, or repeats a property name.</exception>
    public static ModelLayer ReadLayer(string name, ReadOnlySpan<byte> json)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (json.StartsWith("\uFEFF"u8))
        {
            json = json[3..];
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException exception)
        {
            throw Invalid(exception.Path ?? ModelPath.Root, $"Layer '{name}' is not valid JSON: {exception.Message}");
        }

        if (node is not JsonObject patch)
        {
            throw Invalid(ModelPath.Root, $"Layer '{name}' must be a JSON object.");
        }

        List<ModelError> errors = [];
        RejectRepeatedPropertyNames(patch, ModelPath.Root, name, errors);
        if (errors.Count > 0)
        {
            throw new ModelValidationException(errors);
        }

        return new ModelLayer(name, patch);
    }

    private static CohortModel Deserialize(JsonObject merged)
    {
        try
        {
            return merged.Deserialize<CohortModel>(CohortJson.Options)
                ?? throw new InvalidOperationException("A JSON object deserialized to null.");
        }
        catch (JsonException exception)
        {
            // Line positions refer to the merged document, which nobody wrote, so only the path is kept.
            string message = exception.Message;
            int pathSuffix = message.IndexOf(" Path: ", StringComparison.Ordinal);
            throw Invalid(exception.Path ?? ModelPath.Root, pathSuffix < 0 ? message : message[..pathSuffix]);
        }
    }

    // JsonNode materializes objects lazily and only then detects a repeated name, so walk every node now
    // to report it here, against its layer, rather than from deep inside a later merge.
    private static void RejectRepeatedPropertyNames(JsonNode? node, string path, string layerName, List<ModelError> errors)
    {
        switch (node)
        {
            case JsonObject jsonObject:
                KeyValuePair<string, JsonNode?>[] properties;
                try
                {
                    properties = [.. jsonObject];
                }
                catch (ArgumentException exception)
                {
                    errors.Add(new ModelError(path, $"Layer '{layerName}' repeats a property name in one object: {exception.Message}"));
                    return;
                }

                foreach ((string propertyName, JsonNode? value) in properties)
                {
                    RejectRepeatedPropertyNames(value, ModelPath.Property(path, propertyName), layerName, errors);
                }

                break;
            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    RejectRepeatedPropertyNames(array[i], ModelPath.Index(path, i), layerName, errors);
                }

                break;
        }
    }

    private static ModelValidationException Invalid(string path, string message) => new([new ModelError(path, message)]);
}
