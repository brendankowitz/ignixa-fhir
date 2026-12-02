// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// Discards resources, keeping only per-kind resource and byte counts. Not thread-safe.
/// </summary>
public sealed class NullResourceWriter : IResourceWriter
{
    private readonly long[] _resources = new long[ResourceKinds.All.Count];
    private readonly long[] _bytes = new long[ResourceKinds.All.Count];

    /// <summary>
    /// Gets the number of resources written across all kinds.
    /// </summary>
    public long TotalResources { get; private set; }

    /// <summary>
    /// Gets the number of JSON bytes written across all kinds, excluding line terminators.
    /// </summary>
    public long TotalBytes { get; private set; }

    /// <inheritdoc />
    public void Write(ResourceKind kind, ReadOnlySpan<byte> resourceJson)
    {
        var index = (int)ResourceKinds.Get(kind).Kind;
        _resources[index]++;
        _bytes[index] += resourceJson.Length;
        TotalResources++;
        TotalBytes += resourceJson.Length;
    }

    /// <summary>
    /// Gets the number of resources written of <paramref name="kind"/>.
    /// </summary>
    public long Resources(ResourceKind kind) => _resources[(int)ResourceKinds.Get(kind).Kind];

    /// <summary>
    /// Gets the number of JSON bytes written of <paramref name="kind"/>, excluding line terminators.
    /// </summary>
    public long Bytes(ResourceKind kind) => _bytes[(int)ResourceKinds.Get(kind).Kind];
}
