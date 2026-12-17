// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Collections.Immutable;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Freezes model collections at construction: keyed maps become immutable and ordinal-sorted, so
/// enumeration never depends on the order keys were written, and lists become immutable copies.
/// </summary>
internal static class ModelCollections
{
    public static IReadOnlyDictionary<string, T> EmptyMap<T>() => ImmutableSortedDictionary.Create<string, T>(StringComparer.Ordinal);

    public static IReadOnlyList<T> EmptyList<T>() => ImmutableArray<T>.Empty;

    public static IReadOnlyDictionary<string, T> SortedMap<T>(IReadOnlyDictionary<string, T> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source is ImmutableSortedDictionary<string, T> sorted && ReferenceEquals(sorted.KeyComparer, StringComparer.Ordinal)
            ? sorted
            : ImmutableSortedDictionary.CreateRange(StringComparer.Ordinal, source);
    }

    public static IReadOnlyDictionary<string, T>? SortedMapOrNull<T>(IReadOnlyDictionary<string, T>? source) =>
        source is null ? null : SortedMap(source);

    public static IReadOnlyList<T> List<T>(IReadOnlyList<T> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source is ImmutableArray<T> frozen ? frozen : ImmutableArray.CreateRange(source);
    }

    public static IReadOnlyList<T>? ListOrNull<T>(IReadOnlyList<T>? source) => source is null ? null : List(source);
}
