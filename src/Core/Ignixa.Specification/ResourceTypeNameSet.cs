// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

using System.Collections.Frozen;

namespace Ignixa.Specification;

/// <summary>
/// An immutable set of resource type names paired with its <see cref="ReadOnlySpan{T}"/> lookup.
/// </summary>
internal sealed class ResourceTypeNameSet
{
    private readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> _spanLookup;

    public ResourceTypeNameSet(IEnumerable<string> names, StringComparer comparer)
    {
        Names = names.ToFrozenSet(comparer);
        _spanLookup = Names.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public FrozenSet<string> Names { get; }

    public bool Contains(string? name) => name is not null && Names.Contains(name);

    public bool Contains(ReadOnlySpan<char> name) => _spanLookup.Contains(name);
}
