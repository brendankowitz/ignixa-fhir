// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// Builds a run's <c>import-manifest.json</c>: the FHIR <c>Parameters</c> resource a <c>$import</c> request takes,
/// listing every part as one <c>input</c>. <c>$import</c> reads <c>application/fhir+ndjson</c> as plain UTF-8
/// lines, so only uncompressed runs can be imported.
/// </summary>
public static class ImportManifestBuilder
{
    /// <summary>The only input format <c>$import</c> accepts.</summary>
    public const string InputFormat = "application/fhir+ndjson";

    /// <summary>The import mode requested.</summary>
    public const string Mode = "IncrementalLoad";

    /// <summary>The type of the resource built.</summary>
    internal const string ResourceType = "Parameters";

    /// <summary>
    /// Returns a <c>Parameters</c> resource with <c>inputFormat</c>, <c>mode</c>, then one <c>input</c>
    /// (<c>type</c> = the part's FHIR resource type, <c>url</c> = <paramref name="urlPrefix"/> + <c>/</c> + the part's
    /// run-relative path) per part, in shard index then manifest part order. A shard with no parts, or a kind with
    /// none, contributes no input; with no parts at all there is no <c>input</c> parameter.
    /// </summary>
    /// <param name="manifests">The run's shard manifests, in any order.</param>
    /// <param name="urlPrefix">Where the run root is readable from, e.g. a blob container URL; trailing slashes are
    /// ignored, so it joins each path with exactly one <c>/</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="urlPrefix"/> is empty or only slashes, two manifests share a
    /// shard index, or a part names an unknown resource kind.</exception>
    /// <exception cref="InvalidOperationException">A manifest's parts are gzip-compressed.</exception>
    public static JsonObject Build(IEnumerable<ShardManifest> manifests, string urlPrefix)
    {
        ArgumentNullException.ThrowIfNull(manifests);
        ArgumentNullException.ThrowIfNull(urlPrefix);
        return new JsonObject
        {
            ["resourceType"] = ResourceType,
            ["parameter"] = new JsonArray([.. Parameters(manifests, urlPrefix)]),
        };
    }

    /// <summary>
    /// The entries of <see cref="Build"/>'s <c>parameter</c> array, made one at a time, so a manifest too large to hold can be
    /// written as it is enumerated. Arguments are checked, as <see cref="Build"/> documents, while enumerating.
    /// </summary>
    internal static IEnumerable<JsonObject> Parameters(IEnumerable<ShardManifest> manifests, string urlPrefix)
    {
        string prefix = urlPrefix.TrimEnd('/');
        if (prefix.Length == 0)
        {
            throw new ArgumentException("The URL prefix must not be empty.", nameof(urlPrefix));
        }

        yield return Parameter("inputFormat", "valueCode", InputFormat);
        yield return Parameter("mode", "valueCode", Mode);
        int? previousShard = null;
        foreach (ShardManifest manifest in manifests.OrderBy(manifest => manifest.ShardIndex))
        {
            if (manifest.ShardIndex == previousShard)
            {
                throw new ArgumentException($"Shard {manifest.ShardIndex} has more than one manifest.", nameof(manifests));
            }

            previousShard = manifest.ShardIndex;
            if (manifest.Compressed)
            {
                throw new InvalidOperationException(
                    $"Shard {manifest.ShardIndex}'s parts are gzip-compressed, but $import reads only uncompressed {InputFormat}.");
            }

            foreach (PartRecord part in manifest.Parts)
            {
                yield return new JsonObject
                {
                    ["name"] = "input",
                    ["part"] = new JsonArray(
                        Parameter("type", "valueCode", ResourceTypeOf(part.Kind)),
                        Parameter("url", "valueUri", $"{prefix}/{part.Path}")),
                };
            }
        }
    }

    private static JsonObject Parameter(string name, string valueProperty, string value) => new()
    {
        ["name"] = name,
        [valueProperty] = value,
    };

    private static string ResourceTypeOf(string kindName) =>
        ResourceKinds.TryGetByName(kindName, out ResourceKindInfo? info)
            ? info.ResourceType
            : throw new ArgumentException($"Part kind '{kindName}' is not a resource kind name.", nameof(kindName));
}
