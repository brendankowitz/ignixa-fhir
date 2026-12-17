// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Engine;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>
/// A streaming reference census for runs too large to hold in memory: keeps every emitted <c>Type/id</c>, every
/// distinct <c>{"reference": "..."}</c> value with a kind that wrote it, a count per kind and the first
/// <see cref="SamplesPerKind"/> resources of each kind. Not thread-safe.
/// </summary>
internal sealed class CensusWriter(int samplesPerKind) : IResourceWriter
{
    private readonly long[] _counts = new long[ResourceKinds.All.Count];
    private readonly List<byte[]>[] _samples = [.. ResourceKinds.All.Select(_ => new List<byte[]>())];
    private readonly HashSet<string> _emitted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ResourceKind> _references = new(StringComparer.Ordinal);

    public int SamplesPerKind { get; } = samplesPerKind;

    public void Write(ResourceKind kind, ReadOnlySpan<byte> resourceJson)
    {
        _counts[(int)kind]++;
        if (_samples[(int)kind].Count < SamplesPerKind)
        {
            _samples[(int)kind].Add(resourceJson.ToArray());
        }

        string? resourceType = null;
        string? id = null;
        var reader = new Utf8JsonReader(resourceJson);
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                continue;
            }

            int depth = reader.CurrentDepth;
            bool isReference = reader.ValueTextEquals("reference"u8);
            bool isResourceType = depth == 1 && reader.ValueTextEquals("resourceType"u8);
            bool isId = depth == 1 && reader.ValueTextEquals("id"u8);
            reader.Read();
            if (reader.TokenType != JsonTokenType.String)
            {
                continue;
            }

            if (isReference)
            {
                _references.TryAdd(reader.GetString()!, kind);
            }
            else if (isResourceType)
            {
                resourceType = reader.GetString();
            }
            else if (isId)
            {
                id = reader.GetString();
            }
        }

        _emitted.Add($"{resourceType}/{id}");
    }

    public long Count(ResourceKind kind) => _counts[(int)kind];

    public IReadOnlyList<byte[]> Samples(ResourceKind kind) => _samples[(int)kind];

    public int DistinctReferences => _references.Count;

    /// <summary>Every distinct reference that names no emitted resource, with a kind that wrote it.</summary>
    public IReadOnlyList<string> Dangling() =>
        [.. _references.Where(r => !_emitted.Contains(r.Key)).Select(r => $"{r.Value}: {r.Key}").Order(StringComparer.Ordinal)];
}
