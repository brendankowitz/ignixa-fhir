// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

using System.Collections.Frozen;
using Ignixa.Abstractions;
using Ignixa.Specification.Generated;

namespace Ignixa.Specification;

/// <summary>
/// Answers whether a name is a resource type of a core FHIR specification version, without loading that
/// version's schema provider.
/// </summary>
/// <remarks>
/// Known resource types include the abstract <c>Resource</c> and <c>DomainResource</c>; concrete resource types
/// exclude them. Only the core specification is covered: resources installed from packages are not, so use a
/// schema provider when those must count.
/// </remarks>
public static class CoreResourceTypes
{
    /// <summary>Determines whether <paramref name="name"/> is a known resource type, abstract types included.</summary>
    /// <param name="version">The FHIR version whose resource types to search.</param>
    /// <param name="name">The candidate resource type name.</param>
    /// <param name="ignoreCase"><see langword="true"/> to compare with <see cref="StringComparer.OrdinalIgnoreCase"/>.</param>
    /// <returns><see langword="true"/> when the name is a resource type of <paramref name="version"/>.</returns>
    /// <exception cref="NotSupportedException"><paramref name="version"/> is not a supported FHIR version.</exception>
    public static bool IsKnownResourceType(FhirVersion version, string? name, bool ignoreCase = false)
        => Known(version, ignoreCase).Contains(name);

    /// <inheritdoc cref="IsKnownResourceType(FhirVersion, string?, bool)"/>
    public static bool IsKnownResourceType(FhirVersion version, ReadOnlySpan<char> name, bool ignoreCase = false)
        => Known(version, ignoreCase).Contains(name);

    /// <summary>Determines whether <paramref name="name"/> is a concrete (non-abstract) resource type.</summary>
    /// <param name="version">The FHIR version whose resource types to search.</param>
    /// <param name="name">The candidate resource type name.</param>
    /// <param name="ignoreCase"><see langword="true"/> to compare with <see cref="StringComparer.OrdinalIgnoreCase"/>.</param>
    /// <returns><see langword="true"/> when the name is a concrete resource type of <paramref name="version"/>.</returns>
    /// <exception cref="NotSupportedException"><paramref name="version"/> is not a supported FHIR version.</exception>
    public static bool IsConcreteResourceType(FhirVersion version, string? name, bool ignoreCase = false)
        => Concrete(version, ignoreCase).Contains(name);

    /// <inheritdoc cref="IsConcreteResourceType(FhirVersion, string?, bool)"/>
    public static bool IsConcreteResourceType(FhirVersion version, ReadOnlySpan<char> name, bool ignoreCase = false)
        => Concrete(version, ignoreCase).Contains(name);

    /// <summary>Gets the known resource type names of a FHIR version, abstract types included.</summary>
    /// <param name="version">The FHIR version.</param>
    /// <param name="ignoreCase"><see langword="true"/> for a set that compares with <see cref="StringComparer.OrdinalIgnoreCase"/>.</param>
    /// <returns>The resource type names.</returns>
    /// <exception cref="NotSupportedException"><paramref name="version"/> is not a supported FHIR version.</exception>
    public static FrozenSet<string> GetKnownResourceTypes(FhirVersion version, bool ignoreCase = false)
        => Known(version, ignoreCase).Names;

    /// <summary>Gets the concrete (non-abstract) resource type names of a FHIR version.</summary>
    /// <param name="version">The FHIR version.</param>
    /// <param name="ignoreCase"><see langword="true"/> for a set that compares with <see cref="StringComparer.OrdinalIgnoreCase"/>.</param>
    /// <returns>The concrete resource type names.</returns>
    /// <exception cref="NotSupportedException"><paramref name="version"/> is not a supported FHIR version.</exception>
    public static FrozenSet<string> GetConcreteResourceTypes(FhirVersion version, bool ignoreCase = false)
        => Concrete(version, ignoreCase).Names;

    private static ResourceTypeNameSet Known(FhirVersion version, bool ignoreCase) => version switch
    {
        FhirVersion.Stu3 => ignoreCase ? STU3KnownResourceTypes.KnownIgnoreCase : STU3KnownResourceTypes.Known,
        FhirVersion.R4 => ignoreCase ? R4KnownResourceTypes.KnownIgnoreCase : R4KnownResourceTypes.Known,
        FhirVersion.R4B => ignoreCase ? R4BKnownResourceTypes.KnownIgnoreCase : R4BKnownResourceTypes.Known,
        FhirVersion.R5 => ignoreCase ? R5KnownResourceTypes.KnownIgnoreCase : R5KnownResourceTypes.Known,
        FhirVersion.R6 => ignoreCase ? R6KnownResourceTypes.KnownIgnoreCase : R6KnownResourceTypes.Known,
        _ => throw new NotSupportedException($"FHIR version {version} is not supported"),
    };

    private static ResourceTypeNameSet Concrete(FhirVersion version, bool ignoreCase) => version switch
    {
        FhirVersion.Stu3 => ignoreCase ? STU3KnownResourceTypes.ConcreteIgnoreCase : STU3KnownResourceTypes.Concrete,
        FhirVersion.R4 => ignoreCase ? R4KnownResourceTypes.ConcreteIgnoreCase : R4KnownResourceTypes.Concrete,
        FhirVersion.R4B => ignoreCase ? R4BKnownResourceTypes.ConcreteIgnoreCase : R4BKnownResourceTypes.Concrete,
        FhirVersion.R5 => ignoreCase ? R5KnownResourceTypes.ConcreteIgnoreCase : R5KnownResourceTypes.Concrete,
        FhirVersion.R6 => ignoreCase ? R6KnownResourceTypes.ConcreteIgnoreCase : R6KnownResourceTypes.Concrete,
        _ => throw new NotSupportedException($"FHIR version {version} is not supported"),
    };
}
