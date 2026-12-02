// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>
/// Reference integrity over everything a writer holds: every <c>{"reference": "..."}</c> must name an emitted resource.
/// </summary>
internal static class ReferenceCensus
{
    /// <summary>Every reference (as <c>Type/id</c>) in <paramref name="writer"/> that names no resource it holds.</summary>
    public static List<(string Path, string Reference)> Dangling(InMemoryResourceWriter writer)
    {
        List<JsonObject> resources = [.. ResourceKinds.All.SelectMany(kind => EngineRuns.Parse(writer, kind.Kind))];
        HashSet<string> emitted = [.. resources.Select(r => $"{r["resourceType"]}/{r["id"]}")];
        return [.. resources.SelectMany(r => References(r, (string)r["resourceType"]!)).Where(r => !emitted.Contains(r.Reference))];
    }

    /// <summary>Every <c>{"reference": "..."}</c> anywhere in <paramref name="node"/>, with its element path (array indices dropped).</summary>
    public static IEnumerable<(string Path, string Reference)> References(JsonNode? node, string path)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach ((string name, JsonNode? child) in obj)
                {
                    if (name == "reference")
                    {
                        yield return (path, (string)child!);
                    }
                    else
                    {
                        foreach (var reference in References(child, $"{path}.{name}"))
                        {
                            yield return reference;
                        }
                    }
                }

                break;
            case JsonArray array:
                foreach (JsonNode? item in array)
                {
                    foreach (var reference in References(item, path))
                    {
                        yield return reference;
                    }
                }

                break;
        }
    }
}
