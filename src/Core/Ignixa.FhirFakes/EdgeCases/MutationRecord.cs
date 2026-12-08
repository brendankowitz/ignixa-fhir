// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.EdgeCases;

/// <summary>
/// A self-describing record of a single applied mutation, suitable for serialization into a manifest.
/// </summary>
/// <param name="Category">The hierarchical category of the strategy that produced this mutation (e.g. "unicode.rtl").</param>
/// <param name="Path">The FHIR element location of the mutated leaf — the manifest's stable path identifier, taken from <see cref="Ignixa.Abstractions.IElement.Location"/>, so it is resource-prefixed (e.g. "Patient.name[0].family").</param>
/// <param name="Before">The value before mutation.</param>
/// <param name="After">The value after mutation.</param>
/// <param name="Description">A short human-readable description of what the strategy changed.</param>
public sealed record MutationRecord(string Category, string Path, string? Before, string? After, string Description)
{
    /// <summary>
    /// The data-quality fault this mutation injected. Only <see cref="DataQualityPipeline"/> and the cohort engine
    /// (<c>Ignixa.FhirFakes.Cohort</c>) set it, and when they do <see cref="Category"/> is <c>data-quality.&lt;fault&gt;</c>
    /// (such as <c>data-quality.unitVariant</c>); null for edge-case strategies. Not part of
    /// <see cref="MutationManifest.ToJson"/>, whose <see cref="Category"/> already names it.
    /// </summary>
    public FaultKind? Fault { get; init; }
}
