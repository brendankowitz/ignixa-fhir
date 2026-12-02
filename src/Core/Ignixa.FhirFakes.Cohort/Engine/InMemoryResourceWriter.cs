// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// Keeps a copy of every resource, grouped by kind in write order. Intended for tests and small
/// runs. Not thread-safe.
/// </summary>
public sealed class InMemoryResourceWriter : IResourceWriter
{
    private readonly List<byte[]>[] _resources = ResourceKinds.All.Select(_ => new List<byte[]>()).ToArray();

    /// <inheritdoc />
    public void Write(ResourceKind kind, ReadOnlySpan<byte> resourceJson) => _resources[(int)ResourceKinds.Get(kind).Kind].Add(resourceJson.ToArray());

    /// <summary>
    /// Gets copies of the resources written of <paramref name="kind"/>, in write order. Changing a returned array
    /// does not change what the writer holds.
    /// </summary>
    public IReadOnlyList<byte[]> Get(ResourceKind kind) => [.. Stored(kind).Select(resource => resource.ToArray())];

    /// <summary>
    /// Renders the resources of <paramref name="kind"/> as NDJSON: each resource followed by
    /// <c>\n</c>, or the empty string when none were written.
    /// </summary>
    public string ToNdjson(ResourceKind kind)
    {
        var builder = new StringBuilder();
        foreach (byte[] resource in Stored(kind))
        {
            builder.Append(Encoding.UTF8.GetString(resource)).Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>
    /// Gets the stored resources of <paramref name="kind"/> without copying, for callers that only read them (the run
    /// path writes every resource once and must not pay for a copy). Callers must not change the returned arrays.
    /// </summary>
    internal IReadOnlyList<byte[]> Stored(ResourceKind kind) => _resources[(int)ResourceKinds.Get(kind).Kind].AsReadOnly();
}
