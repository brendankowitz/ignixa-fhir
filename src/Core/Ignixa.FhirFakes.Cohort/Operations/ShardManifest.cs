// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// The record of one complete shard, written after all its parts are committed: a shard is complete if and only if
/// its manifest exists. Serialize with <see cref="ShardManifestJson"/>.
/// </summary>
/// <param name="ShardIndex">The shard's index (names its parts and manifest; see <see cref="RunLayout"/>).</param>
/// <param name="FirstPatient">First patient index generated, inclusive.</param>
/// <param name="EndPatient">Last patient index generated, exclusive.</param>
/// <param name="Kinds">Totals by <see cref="Engine.ResourceKindInfo.Name"/>.</param>
/// <param name="Parts">Every committed part of the shard, in resource kind then part order.</param>
/// <param name="FaultCounts">
/// Every fault injected into the shard's written output, counted by <see cref="Messiness.FaultEntry.Name"/>: exact, and
/// complete whether or not a ledger was written or cut short. Only faults that occurred are listed (as
/// <see cref="Messiness.FaultCounter.Counts"/> gives them); the catalogue is closed, so an absent fault occurred 0 times
/// and a clean run lists none.
/// </param>
/// <param name="ModelHash">The effective model's hash (<see cref="Model.EffectiveModel.Hash"/>).</param>
/// <param name="EngineVersion">The <see cref="CohortInfo.EngineVersion"/> that generated the shard.</param>
/// <param name="Seed">The run seed.</param>
/// <param name="Truncations">Resources the heavy-tail cap (<c>volumes.maxResourcesPerPatient</c>) dropped from the shard's patients.</param>
/// <param name="Compressed">Whether parts are stored gzip-compressed.</param>
public sealed record ShardManifest(
    int ShardIndex,
    long FirstPatient,
    long EndPatient,
    IReadOnlyDictionary<string, KindTotals> Kinds,
    IReadOnlyList<PartRecord> Parts,
    IReadOnlyDictionary<string, long> FaultCounts,
    string ModelHash,
    int EngineVersion,
    ulong Seed,
    long Truncations,
    bool Compressed);
