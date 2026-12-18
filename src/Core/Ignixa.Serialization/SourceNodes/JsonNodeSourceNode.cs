// -------------------------------------------------------------------------------------------------
// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.Serialization.Utilities;

namespace Ignixa.Serialization.SourceNodes;

/// <summary>
/// Wraps a JsonNode (JsonObject, JsonArray, or JsonValue) as an ISourceNavigator.
/// Implements FHIR-specific logic for shadow properties, extensions, and choice types.
/// </summary>
/// <remarks>
/// This class handles raw JSON structure navigation without type awareness.
/// For type-enriched navigation (IElement), use <see cref="SchemaAwareElementExtensions.ToElement"/>.
/// </remarks>
public class JsonNodeSourceNode : ISourceNavigator
{
    private const string _resourceType = "resourceType";
    private const char _shadowNodePrefix = '_';
    internal const char ChoiceTypeSuffix = '*';

    private static readonly Dictionary<string, Lazy<IEnumerable<ISourceNavigator>>> EmptyNodes = [];

    private readonly JsonNode? _contentNode;
    private readonly int? _arrayIndex;
    private readonly JsonNode? _valueNode;
    private Dictionary<string, Lazy<IEnumerable<ISourceNavigator>>>? _cachedNodes;

    protected JsonNodeSourceNode(JsonNode? valueNode, JsonNode? contentNode, string name, int? arrayIndex, string location)
    {
        _valueNode = valueNode;
        _contentNode = contentNode;
        _arrayIndex = arrayIndex;
        Name = name;
        Location = location;
    }

    public string ResourceType => _contentNode is JsonObject obj ? GetResourceTypePropertyFromObject(obj, Name) : null;

    public string Name { get; }

    public string Text
    {
        get
        {
            if (_valueNode is JsonValue jsonValue)
            {
                try
                {
                    // Try to get as string
                    if (jsonValue.TryGetValue(out string stringValue))
                    {
                        return stringValue?.Trim();
                    }

                    // Try to get raw value as string
                    var rawText = jsonValue.ToJsonString();
                    if (!string.IsNullOrWhiteSpace(rawText))
                    {
                        return PrimitiveTypeConverter.ConvertTo<string>(rawText.Trim().Trim('"'));
                    }
                }
                catch
                {
                    // Fallback to JSON representation
                    return _valueNode.ToJsonString().Trim('"');
                }
            }

            // Objects and arrays don't have text
            if (_valueNode is JsonObject or JsonArray)
            {
                return null;
            }

            return null;
        }
    }

    public string Location { get; }

    /// <summary>
    /// Indicates whether this node has an actual primitive value (not just extensions).
    /// </summary>
    public bool HasPrimitiveValue => _valueNode is JsonValue;

    public T? Meta<T>() where T : class
    {
        if (this is T typed)
        {
            return typed;
        }

        // Expose the underlying JsonNode for direct mutation
        if (typeof(T) == typeof(JsonNode))
        {
            // Return the content node (JsonObject) if available, otherwise the value node
            var node = _contentNode ?? _valueNode;
            return node as T;
        }

        // Expose the primitive VALUE node specifically (never the shadow/content object).
        // When a FHIR primitive carries both a value and a "_value" shadow (extensions/id),
        // Meta<JsonNode>() returns the shadow object; callers that need to inspect the raw
        // primitive value (e.g. strict primitive validation) request this instead.
        if (typeof(T) == typeof(JsonPrimitiveValueNode))
        {
            return _valueNode is JsonValue valueNode
                ? new JsonPrimitiveValueNode(valueNode) as T
                : null;
        }

        return null;
    }

    // ========== ISourceNavigator Implementation ==========

    public IEnumerable<ISourceNavigator> Children(string? name = null)
    {
        Dictionary<string, Lazy<IEnumerable<ISourceNavigator>>> cachedNodes = GetOrCreateCachedNodes();

        if (string.IsNullOrWhiteSpace(name))
        {
            return cachedNodes.Count == 0 ? [] : cachedNodes.SelectMany(x => x.Value.Value);
        }

        // Handle choice type suffix (e.g., "value*" matches "valueString", "valueCode", etc.)
        if (name.EndsWith(ChoiceTypeSuffix))
        {
            string matchPrefix = name.TrimEnd(ChoiceTypeSuffix);
            return cachedNodes
                .Where(x => x.Key.StartsWith(matchPrefix, StringComparison.Ordinal))
                .SelectMany(x => x.Value.Value)
                .ToArray();
        }

        if (cachedNodes.TryGetValue(name, out Lazy<IEnumerable<ISourceNavigator>> exactMatch))
        {
            return exactMatch.Value;
        }

        return [];
    }

    internal IEnumerable<ISourceNavigator> ChildrenWithPrefix(string prefix)
    {
        Dictionary<string, Lazy<IEnumerable<ISourceNavigator>>> cachedNodes = GetOrCreateCachedNodes();
        if (cachedNodes.Count == 0)
        {
            return [];
        }

        List<ISourceNavigator>? matches = null;
        IEnumerable<ISourceNavigator>? singleMatch = null;
        foreach (KeyValuePair<string, Lazy<IEnumerable<ISourceNavigator>>> kvp in cachedNodes)
        {
            if (kvp.Key.Length > prefix.Length && kvp.Key.StartsWith(prefix, StringComparison.Ordinal))
            {
                IEnumerable<ISourceNavigator> children = kvp.Value.Value;
                if (singleMatch is null && matches is null)
                {
                    singleMatch = children;
                }
                else
                {
                    if (matches is null)
                    {
                        matches = [.. singleMatch!];
                        singleMatch = null;
                    }

                    matches.AddRange(children);
                }
            }
        }

        return matches ?? singleMatch ?? [];
    }

    private Dictionary<string, Lazy<IEnumerable<ISourceNavigator>>> GetOrCreateCachedNodes()
    {
        var cached = Volatile.Read(ref _cachedNodes);
        if (cached is not null)
        {
            return cached;
        }

        if (_contentNode is JsonObject obj)
        {
            // JsonObject lazily materializes its internal dictionary on first access, so concurrent
            // readers of a shared element serialize this one-time property scan. Other reads of the
            // object, such as ResourceType, are not locked.
            lock (obj)
            {
                cached = Volatile.Read(ref _cachedNodes);
                if (cached is not null)
                {
                    return cached;
                }

                Dictionary<string, Lazy<IEnumerable<ISourceNavigator>>> list;
                if (obj.Count == 0)
                {
                    list = EmptyNodes;
                }
                else
                {
                    list = new Dictionary<string, Lazy<IEnumerable<ISourceNavigator>>>();
                    foreach ((string, Lazy<IEnumerable<ISourceNavigator>>) item in ProcessObjectProperties(
                        obj.Select(x => (x.Key, x.Value)),
                        Location))
                    {
                        list.Add(item.Item1, item.Item2);
                    }
                }

                Volatile.Write(ref _cachedNodes, list);
                return list;
            }
        }

        Volatile.Write(ref _cachedNodes, EmptyNodes);
        return EmptyNodes;
    }

    /// <summary>
    /// Creates a new JsonNodeSourceNode from a JsonNode (public factory method for external use).
    /// </summary>
    /// <param name="node">The JsonNode to wrap.</param>
    /// <param name="name">The name of the root node (default: "root").</param>
    /// <returns>An ISourceNavigator wrapping the JsonNode.</returns>
    public static ISourceNavigator Create(JsonNode node, string name = "root")
    {
        if (node is JsonObject obj)
        {
            return FromRoot(obj, name);
        }

        return new JsonNodeSourceNode(node, node, name, null, name);
    }

    internal static JsonNodeSourceNode FromProperty(JsonObject owner, string name, int index)
    {
        var item = owner[name];
        var shadow = owner["_" + name];
        if (item is null)
        {
            item = shadow;
            shadow = null;
        }

        int count = Math.Max(PropertyCount(item), PropertyCount(shadow));
        if (index < 0 || index >= count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        return CreatePropertyNode(name, FromRoot(owner).Location,
            PropertyItem(item, index), PropertyItem(shadow, index),
            item is JsonArray || shadow is JsonArray, item is JsonArray ? index : null, index);

        static int PropertyCount(JsonNode? node) => node is JsonArray array ? array.Count : node is null ? 0 : 1;
        static JsonNode? PropertyItem(JsonNode? node, int i) => node is JsonArray array
            ? i < array.Count ? array[i] : null
            : i == 0 ? node : null;
    }

    internal static JsonNodeSourceNode FromRoot(JsonObject rootNode, string name = "")
    {
        string resourceType = GetResourceTypePropertyFromObject(rootNode, name);
        return new JsonNodeSourceNode(null, rootNode, name, null, resourceType);
    }

    /// <summary>
    /// Process object properties with FHIR shadow property pairing.
    /// Groups properties by base name (trimming '_' prefix) and pairs them.
    /// </summary>
    [SuppressMessage("StyleCop.CSharp.ReadabilityRules", "SA1414:Tuple types in signatures should have element names", Justification = "Internal method for processing object properties.")]
    internal static List<(string, Lazy<IEnumerable<ISourceNavigator>>)> ProcessObjectProperties(
        IEnumerable<(string Name, JsonNode? Value)> objectEnumerator,
        string location)
    {
        var list = new List<(string, Lazy<IEnumerable<ISourceNavigator>>)>();

        // Group by base name (trim '_' prefix) to pair regular properties with shadow properties
        foreach (IGrouping<string, (string Name, JsonNode? Value)> item in objectEnumerator
                     .Where(x => x.Value != null) // Skip null values
                     .GroupBy(x => x.Name.TrimStart(_shadowNodePrefix))
                     .Where(x => !string.Equals(x.Key, _resourceType, StringComparison.OrdinalIgnoreCase)))
        {
            if (item.Count() == 1)
            {
                (string Name, JsonNode? Value) innerItem = item.First();

                if (innerItem.Name.StartsWith(_shadowNodePrefix))
                {
                    // Shadow-only property (e.g., _birthDate without birthDate).
                    // Use the base name for schema lookup and pass value as shadow content.
                    string baseName = innerItem.Name.TrimStart(_shadowNodePrefix);
                    (string Name, Lazy<IEnumerable<ISourceNavigator>>) values = (
                        baseName,
                        new Lazy<IEnumerable<ISourceNavigator>>(() => JsonNodeToSourceNodes(baseName, location, innerItem.Value!, null).ToList())
                    );
                    list.Add(values);
                }
                else
                {
                    (string Name, Lazy<IEnumerable<ISourceNavigator>>) values = (
                        innerItem.Name,
                        new Lazy<IEnumerable<ISourceNavigator>>(() => JsonNodeToSourceNodes(innerItem.Name, location, innerItem.Value!).ToList())
                    );
                    list.Add(values);
                }
            }
            else if (item.Count() == 2)
            {
                // Property with shadow (e.g., birthDate + _birthDate)
                (string Name, JsonNode? Value) innerItem = item.SingleOrDefault(x => !x.Name.StartsWith(_shadowNodePrefix));
                (string Name, JsonNode? Value) shadowItem = item.SingleOrDefault(x => x.Name.StartsWith(_shadowNodePrefix));
                (string Name, Lazy<IEnumerable<ISourceNavigator>>) values = (
                    innerItem.Name,
                    new Lazy<IEnumerable<ISourceNavigator>>(() => JsonNodeToSourceNodes(innerItem.Name, location, innerItem.Value!, shadowItem.Value).ToList())
                );
                list.Add(values);
            }
            else
            {
                throw new NotSupportedException($"Expected 1 or 2 nodes with name '{item.Key}', found {item.Count()}");
            }
        }

        return list;
    }

    /// <summary>
    /// Converts JsonNode to ISourceNavigator instances, handling arrays and shadow property pairing.
    /// </summary>
    private static IEnumerable<ISourceNavigator> JsonNodeToSourceNodes(
        string name,
        string location,
        JsonNode item,
        JsonNode? shadowItem = null)
    {
        (IReadOnlyList<JsonNode?> List, bool ArrayProperty) itemList = ExpandArray(item);
        (IReadOnlyList<JsonNode?> List, bool ArrayProperty)? shadowItemList = shadowItem != null
            ? ExpandArray(shadowItem)
            : (Array.Empty<JsonNode?>(), false);

        bool isArray = shadowItemList.Value.ArrayProperty || itemList.ArrayProperty;
        int maxCount = Math.Max(itemList.List.Count, shadowItemList.Value.List.Count);

        for (int i = 0; i < maxCount; i++)
        {
            JsonNode? first = ItemAt(itemList.List, i);
            JsonNode? shadow = ItemAt(shadowItemList.Value.List, i);

            yield return CreatePropertyNode(name, location, first, shadow,
                isArray, itemList.ArrayProperty ? i : null, i);
        }

        static (IReadOnlyList<JsonNode?> List, bool ArrayProperty) ExpandArray(JsonNode prop)
        {
            if (prop == null)
            {
                return ([], false);
            }

            if (prop is JsonArray array)
            {
                // Preserve nulls in the array - they may have shadow properties with extensions
                return (array.ToList(), true);
            }

            return ([prop], false);
        }

        static JsonNode? ItemAt(IReadOnlyList<JsonNode?> list, int i)
        {
            return list?.Count > i ? list[i] : null;
        }
    }

    private static JsonNodeSourceNode CreatePropertyNode(
        string name, string location, JsonNode? first, JsonNode? shadow, bool isArray, int? arrayIndex, int index)
    {
        string arrayText = isArray ? $"[{index}]" : null;
        return new JsonNodeSourceNode(
            first is JsonObject ? shadow : first,
            first is JsonObject ? first : shadow,
            name, arrayIndex, $"{location}.{name}{arrayText}");
    }

    private static string? GetResourceTypePropertyFromObject(JsonObject obj, string name)
    {
        if (!obj.TryGetPropertyValue(_resourceType, out var typeNode))
        {
            return null;
        }

        // Only return resourceType if it's a string and not the special "instance" case
        if (typeNode is JsonValue value && name != "instance")
        {
            if (value.TryGetValue(out string stringValue))
            {
                return stringValue;
            }
        }

        return null;
    }
}
