// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// A reference-integrity census of a corpus: for every element path that holds FHIR References, how many there are
/// (<c>Total</c>) and how many name a resource present in the corpus (<c>Resolved</c>). A Reference is any JSON object
/// with a string <c>reference</c>; its path is the resource type and the element names leading to it, array indices
/// dropped, e.g. <c>Observation.specimen</c> or <c>Encounter.location.location</c>. Records may arrive in any order:
/// a reference to a resource that appears later still resolves, because resolution is settled when
/// <see cref="Paths"/> is first read. Not thread-safe.
/// </summary>
/// <remarks>
/// <para>A reference resolves when it is literal, <c>[base/]&lt;Type&gt;/&lt;id&gt;[/_history/&lt;version&gt;]</c>, and
/// some observed resource has that type and id. Every other form (<c>urn:uuid:</c>, a contained <c>#id</c>) counts in
/// <c>Total</c> only; a Reference with only an <c>identifier</c> is not counted at all. Properties
/// whose name is not a FHIR element name (an ASCII letter, then letters or digits, optionally after one <c>_</c>) are not
/// walked, so a path never carries free text.</para>
/// <para>Memory: one 128-bit hash per observed resource (about 28 to 56 bytes with set overhead), plus one entry per
/// distinct (path, target) among references whose target had not been seen yet when they were observed (about 48 bytes
/// each), plus the paths themselves (at most <see cref="MaxPaths"/>). Reading <see cref="Paths"/> releases both. That
/// grows with the corpus and suits learning on one machine; ids are kept only as hashes.</para>
/// <para>The counts depend only on the multiset of resources, never on their order.</para>
/// </remarks>
internal sealed class ReferencePathCensus
{
    /// <summary>The most distinct reference paths a corpus may hold; FHIR R4 resources have far fewer.</summary>
    public const int MaxPaths = 4096;

    private const int MaxNameLength = 64;
    private const string History = "/_history/";
    private const ulong KeySeed = 0x7265_6665_7265_6E63; // "referenc"

    private static readonly SearchValues<char> AsciiLettersAndDigits = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789");

    private readonly HashSet<UInt128> _resources = [];
    private readonly Dictionary<string, int> _pathIndex = new(StringComparer.Ordinal);
    private readonly List<long> _totals = [];
    private readonly List<long> _resolved = [];
    private readonly Dictionary<(int Path, UInt128 Target), long> _pending = [];
    private IReadOnlyDictionary<string, (long Total, long Resolved)>? _paths;

    /// <summary>
    /// The reference counts per path, ordinal-sorted by path. The first read settles forward references and seals the
    /// census.
    /// </summary>
    public IReadOnlyDictionary<string, (long Total, long Resolved)> Paths => _paths ??= Seal();

    /// <summary>Observes one resource: records it as a reference target and counts every Reference it holds.</summary>
    /// <param name="resource">A FHIR resource object; only read during the call.</param>
    /// <exception cref="InvalidDataException">The resource has no <c>resourceType</c> naming a FHIR resource type, or the
    /// corpus now holds more than <see cref="MaxPaths"/> reference paths. Nothing of the resource is counted in the first
    /// case; in the second the census is incomplete and should be discarded.</exception>
    /// <exception cref="InvalidOperationException"><see cref="Paths"/> has been read.</exception>
    public void Observe(JsonElement resource)
    {
        if (_paths is not null)
        {
            throw new InvalidOperationException("The reference census has been read; it observes no more resources.");
        }

        string type = resource.ValueKind == JsonValueKind.Object
            && FhirReference.StringProperty(resource, "resourceType") is { } name
            && FhirReference.IsResourceTypeName(name)
                ? name
                : throw new InvalidDataException("The resource has no resourceType naming a FHIR resource type.");
        if (FhirReference.StringProperty(resource, "id") is { Length: > 0 } id)
        {
            _resources.Add(Key(type, id));
        }

        Walk(resource, type);
    }

    private static bool IsElementName(string name)
    {
        ReadOnlySpan<char> span = name.StartsWith('_') ? name.AsSpan(1) : name;
        return span.Length is > 0 and <= MaxNameLength && char.IsAsciiLetter(span[0]) && !span.ContainsAnyExcept(AsciiLettersAndDigits);
    }

    private static UInt128 Key(ReadOnlySpan<char> type, ReadOnlySpan<char> id) => StableHash.Hash128(string.Concat(type, "/", id), KeySeed);

    // The target of a literal reference, [base/]Type/id[/_history/version]; false for every other form.
    private static bool TryTarget(string reference, out UInt128 target)
    {
        target = default;
        int history = reference.IndexOf(History, StringComparison.Ordinal);
        ReadOnlySpan<char> path = history < 0 ? reference : reference.AsSpan(0, history);
        int slash = path.LastIndexOf('/');
        if (slash <= 0 || slash == path.Length - 1)
        {
            return false;
        }

        ReadOnlySpan<char> id = path[(slash + 1)..];
        ReadOnlySpan<char> type = path[..slash];
        type = type[(type.LastIndexOf('/') + 1)..];
        if (!FhirReference.IsResourceTypeName(type))
        {
            return false;
        }

        target = Key(type, id);
        return true;
    }

    private void Walk(JsonElement element, string path)
    {
        if (element.TryGetProperty("reference", out JsonElement reference) && reference.ValueKind == JsonValueKind.String)
        {
            Count(path, reference.GetString()!);
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            // Only containers can hold a Reference, so primitives are skipped before their path is built.
            if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array && IsElementName(property.Name))
            {
                Descend(property.Value, $"{path}.{property.Name}");
            }
        }
    }

    private void Descend(JsonElement value, string path)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            Walk(value, path);
            return;
        }

        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                Descend(item, path);
            }
        }
    }

    private void Count(string path, string reference)
    {
        int index = PathIndex(path);
        _totals[index]++;
        if (!TryTarget(reference, out UInt128 target))
        {
            return;
        }

        if (_resources.Contains(target))
        {
            _resolved[index]++;
        }
        else
        {
            (int, UInt128) pending = (index, target);
            _pending[pending] = _pending.GetValueOrDefault(pending) + 1;
        }
    }

    private int PathIndex(string path)
    {
        if (_pathIndex.TryGetValue(path, out int index))
        {
            return index;
        }

        if (_pathIndex.Count == MaxPaths)
        {
            throw new InvalidDataException(string.Create(
                CultureInfo.InvariantCulture, $"The corpus holds more than {MaxPaths} distinct reference paths."));
        }

        index = _pathIndex.Count;
        _pathIndex[path] = index;
        _totals.Add(0);
        _resolved.Add(0);
        return index;
    }

    private SortedDictionary<string, (long Total, long Resolved)> Seal()
    {
        foreach (((int path, UInt128 target), long count) in _pending)
        {
            if (_resources.Contains(target))
            {
                _resolved[path] += count;
            }
        }

        var paths = new SortedDictionary<string, (long Total, long Resolved)>(StringComparer.Ordinal);
        foreach ((string path, int index) in _pathIndex)
        {
            paths[path] = (_totals[index], _resolved[index]);
        }

        _pending.Clear();
        _pending.TrimExcess();
        _resources.Clear();
        _resources.TrimExcess();
        return paths;
    }
}
