// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>The scalar leaves of two versions of one resource, by dotted path, as raw JSON text (strings quoted).</summary>
internal sealed record LeafDiff(
    IReadOnlyDictionary<string, string> Before,
    IReadOnlyDictionary<string, string> After,
    IReadOnlyList<string> Removed,
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Changed)
{
    public static LeafDiff Of(byte[] before, byte[] after)
    {
        Dictionary<string, string> b = Leaves(before);
        Dictionary<string, string> a = Leaves(after);
        return new LeafDiff(
            b,
            a,
            [.. b.Keys.Where(path => !a.ContainsKey(path))],
            [.. a.Keys.Where(path => !b.ContainsKey(path))],
            [.. b.Keys.Where(path => a.TryGetValue(path, out string? value) && value != b[path])]);
    }

    public override string ToString() =>
        $"removed [{string.Join(", ", Removed)}], added [{string.Join(", ", Added.Select(p => $"{p}={After[p]}"))}], "
        + $"changed [{string.Join(", ", Changed.Select(p => $"{p}: {Before[p]} -> {After[p]}"))}]";

    private static Dictionary<string, string> Leaves(byte[] resource)
    {
        Dictionary<string, string> leaves = new(StringComparer.Ordinal);
        Walk(JsonNode.Parse(resource)!, string.Empty, leaves);
        return leaves;
    }

    private static void Walk(JsonNode node, string path, Dictionary<string, string> leaves)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach ((string key, JsonNode? child) in obj)
                {
                    Walk(child!, path.Length == 0 ? key : $"{path}.{key}", leaves);
                }

                break;
            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    Walk(array[i]!, $"{path}[{i}]", leaves);
                }

                break;
            default:
                leaves.Add(path, node.ToJsonString());
                break;
        }
    }
}
