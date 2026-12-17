// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.Serialization.SourceNodes;

namespace Ignixa.FhirFakes.EdgeCases;

/// <summary>
/// Reaches and replaces the JSON value behind a schema-typed primitive leaf: the value node knows its own parent, so
/// replacement needs no object-property or array-element bookkeeping (the technique of <c>JsonNodeMutator</c>).
/// </summary>
internal static class JsonLeaf
{
    /// <summary>The JSON value backing <paramref name="leaf"/>, or null when it has none (such as a shadow-only primitive).</summary>
    public static JsonValue? ResolveValueNode(IElement leaf)
    {
        // When a primitive carries both a value and a "_value" shadow object, Meta<JsonNode>() returns the shadow;
        // Meta<JsonPrimitiveValueNode>() reaches the real value node. Prefer it, then fall back to Meta<JsonNode>() for
        // the common value-only case.
        if (leaf.Meta<JsonPrimitiveValueNode>() is { } primitive)
        {
            return primitive.Value;
        }

        return leaf.Meta<JsonNode>() as JsonValue;
    }

    /// <summary>Replaces <paramref name="node"/> in its parent object or array with <paramref name="replacement"/>.</summary>
    /// <param name="node">The value node to replace.</param>
    /// <param name="replacement">The node written in its place.</param>
    /// <param name="path">The leaf's element location, named in any error.</param>
    /// <exception cref="InvalidOperationException"><paramref name="node"/> is not a child of a mutable container.</exception>
    public static void Replace(JsonNode node, JsonNode replacement, string path)
    {
        switch (node.Parent)
        {
            case JsonArray array:
                int index = array.IndexOf(node);
                if (index < 0)
                {
                    throw new InvalidOperationException($"Leaf at '{path}' was not found in its parent array.");
                }

                array[index] = replacement;
                break;
            case JsonObject parent:
                parent[PropertyName(parent, node, path)] = replacement;
                break;
            default:
                throw new InvalidOperationException($"Leaf at '{path}' has no mutable parent container.");
        }
    }

    private static string PropertyName(JsonObject parent, JsonNode child, string path)
    {
        foreach (KeyValuePair<string, JsonNode?> property in parent)
        {
            if (ReferenceEquals(property.Value, child))
            {
                return property.Key;
            }
        }

        throw new InvalidOperationException($"Leaf at '{path}' was not found in its parent object.");
    }
}
