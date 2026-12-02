// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// Everything a shard task needs to regenerate its part of a planned run exactly (<c>plan.json</c>): the run's size
/// and split, its seed, and the full effective model (with its overlays, if any) with the hash and engine version it was
/// planned under. A task refuses to run when the model no longer hashes to <see cref="ModelHash"/> or its engine version
/// differs.
/// </summary>
/// <param name="Patients">Patients in the whole run.</param>
/// <param name="Shards">Shards the run is split into (see <see cref="ShardMath.Range"/>); at least 1.</param>
/// <param name="Seed">The run seed.</param>
/// <param name="ModelHash">The hash of <paramref name="EffectiveModel"/> (<see cref="Model.EffectiveModel.Hash"/>), or with
/// overlays the run hash of it, <see cref="Overlays"/> and <see cref="OverlayTail"/> together (canonical, so key order does not
/// matter).</param>
/// <param name="EngineVersion">The <see cref="CohortInfo.EngineVersion"/> the run was planned for.</param>
/// <param name="Flavor">The cohort flavor (<see cref="CohortInfo.FlavorName"/>).</param>
/// <param name="EffectiveModel">The merged base model document (every model layer applied, the cli layer included, overlays
/// not), loaded by tasks as their only layer.</param>
/// <param name="ShardTargetBytes">The uncompressed NDJSON bytes per shard the split was sized for.</param>
public sealed record RunPlan(
    long Patients,
    int Shards,
    ulong Seed,
    string ModelHash,
    int EngineVersion,
    string Flavor,
    JsonObject EffectiveModel,
    long ShardTargetBytes)
{
    /// <summary>The run's overlay documents, as given, in the order they apply; empty for none.</summary>
    public IReadOnlyList<JsonObject> Overlays { get; init; } = [];

    /// <summary>
    /// With overlays, the cli layer the run was planned with (null for none), which tasks re-apply over every overlay
    /// combination so it wins over overlay patches; always null without overlays, since the effective model already holds it.
    /// </summary>
    public JsonObject? OverlayTail { get; init; }
}
