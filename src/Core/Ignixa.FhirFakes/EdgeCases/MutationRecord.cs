// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Serialization;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.EdgeCases;

/// <summary>
/// A self-describing record of a single applied mutation, suitable for serialization into a manifest.
/// </summary>
/// <param name="Category">The hierarchical category of the strategy that produced this mutation (e.g. "unicode.rtl").</param>
/// <param name="Path">The resource-prefixed location of the mutated element (e.g. "Patient.name[0].family"), taken from <see cref="Ignixa.Abstractions.IElement.Location"/>; the manifest's stable path identifier.</param>
/// <param name="Before">The value before mutation.</param>
/// <param name="After">The value after mutation.</param>
/// <param name="Description">A short human-readable description of what the strategy changed.</param>
public sealed record MutationRecord(string Category, string Path, string? Before, string? After, string Description)
{
    /// <summary>
    /// The data-quality fault this mutation injected, derived from <see cref="Category"/>: the fault whose
    /// <see cref="DataQualityPipeline"/> category it is (<c>data-quality.&lt;fault&gt;</c>, such as
    /// <c>data-quality.unitVariant</c>), or null for an edge-case category or any other category. Computed, so it is
    /// never a second source of truth and takes no part in equality; not serialized, as <see cref="Category"/> already
    /// names it.
    /// </summary>
    [JsonIgnore]
    public FaultKind? Fault => SingleResourceFaults.FaultOf(Category);
}
