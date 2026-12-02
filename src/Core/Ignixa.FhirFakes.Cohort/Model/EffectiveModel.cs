// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// A validated cohort model together with the merged document it came from and that document's hash.
/// Immutable: <see cref="Merged"/> hands out copies, so <see cref="Hash"/> always describes <see cref="Model"/>.
/// </summary>
public sealed class EffectiveModel
{
    private readonly JsonObject _merged;

    internal EffectiveModel(CohortModel model, JsonObject merged, string hash)
    {
        Model = model;
        _merged = merged;
        Hash = hash;
    }

    /// <summary>The validated model.</summary>
    public CohortModel Model { get; }

    /// <summary>32 lower-case hex digits identifying the merged document by content; recorded in run manifests.</summary>
    public string Hash { get; }

    /// <summary>A fresh copy of the merged document (all layers applied) on every call.</summary>
    public JsonObject Merged => (JsonObject)_merged.DeepClone();
}
