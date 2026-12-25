// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Generation;
using Ignixa.Models;
using Ignixa.Serialization.SourceNodes;

namespace Ignixa.FhirFakes;

/// <summary>
/// Composes an ordered set of resources into a FHIR transaction or batch Bundle. Shared by
/// <see cref="Scenarios.ScenarioContext"/> and the workflow CLI so both emit identically-shaped bundles.
/// </summary>
/// <remarks>
/// A bundle holds each type and id once: a resource given again with equal content is written once, at its first position.
/// </remarks>
public static class ResourceBundleComposer
{
    /// <summary>
    /// Creates a transaction Bundle: each entry uses a client-assigned <c>urn:uuid</c> fullUrl and a
    /// POST request, so the server assigns server ids and resolves cross-references.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="resources"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A resource is <see langword="null"/> or has no type or id, or two resources with
    /// different content share a type and id.</exception>
    public static Bundle ToTransactionBundle(IEnumerable<ResourceJsonNode> resources) =>
        Compose(resources, "transaction", CreateTransactionEntry);

    /// <summary>
    /// Creates a batch Bundle: each entry uses a resolved <c>ResourceType/id</c> fullUrl and a PUT
    /// request, suitable when the resources already carry their final ids.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="resources"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A resource is <see langword="null"/> or has no type or id, or two resources with
    /// different content share a type and id.</exception>
    public static Bundle ToBatchBundle(IEnumerable<ResourceJsonNode> resources) =>
        Compose(resources, "batch", CreateBatchEntry);

    private static Bundle Compose(
        IEnumerable<ResourceJsonNode> resources,
        string bundleType,
        Func<ResourceJsonNode, JsonObject> entryFactory)
    {
        ArgumentNullException.ThrowIfNull(resources);

        var entries = new JsonArray();
        var firstByIdentity = new Dictionary<(string Type, string Id), (int Index, ResourceJsonNode Resource)>();
        var index = 0;
        foreach (var resource in resources)
        {
            if (resource is null)
            {
                throw new ArgumentException($"Resource at index {index} is null and cannot be added to a {bundleType} bundle.", nameof(resources));
            }

            if (string.IsNullOrEmpty(resource.ResourceType))
            {
                throw new ArgumentException($"Resource at index {index} has no resourceType and cannot be added to a {bundleType} bundle.", nameof(resources));
            }

            if (string.IsNullOrEmpty(resource.Id))
            {
                throw new ArgumentException($"{resource.ResourceType} resource at index {index} has no id and cannot be added to a {bundleType} bundle.", nameof(resources));
            }

            var identity = (resource.ResourceType, resource.Id);
            if (!firstByIdentity.TryGetValue(identity, out var first))
            {
                firstByIdentity.Add(identity, (index, resource));
                entries.Add(entryFactory(resource));
            }
            else if (!JsonNode.DeepEquals(first.Resource.MutableNode, resource.MutableNode))
            {
                throw new ArgumentException(
                    $"The resources at index {first.Index} and index {index} are different but are both {resource.ResourceType}/{resource.Id}, so they cannot be added to one {bundleType} bundle. " +
                    "Graphs generated separately under one seed can share ids; generate each with its own seed.",
                    nameof(resources));
            }

            index++;
        }

        var bundleNode = new JsonObject
        {
            ["resourceType"] = "Bundle",
            ["id"] = ContentIds.Derive(
                "Bundle/" + bundleType,
                entries),
            ["type"] = bundleType,
            ["entry"] = entries,
        };

        return new Bundle(bundleNode);
    }

    private static JsonObject CreateTransactionEntry(ResourceJsonNode resource) => new()
    {
        ["fullUrl"] = $"urn:uuid:{resource.Id}",
        ["resource"] = resource.MutableNode.DeepClone(),
        ["request"] = new JsonObject
        {
            ["method"] = "POST",
            ["url"] = resource.ResourceType,
        },
    };

    private static JsonObject CreateBatchEntry(ResourceJsonNode resource) => new()
    {
        ["fullUrl"] = $"{resource.ResourceType}/{resource.Id}",
        ["resource"] = resource.MutableNode.DeepClone(),
        ["request"] = new JsonObject
        {
            ["method"] = "PUT",
            ["url"] = $"{resource.ResourceType}/{resource.Id}",
        },
    };
}
