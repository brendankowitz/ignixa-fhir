// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>The golden model with a fault layer: the local code system canonical and the given rates at a scale.</summary>
internal static class FaultModels
{
    public const string LocalSystem = "http://ignixa.dev/fhir/cohort/CodeSystem/local";

    /// <summary>Every fault, in catalogue order.</summary>
    public static readonly FaultKind[] AllFaults = [.. FaultCatalogue.All.Select(entry => entry.Kind)];

    /// <summary>The faults that change a field of the resource they are decided for.</summary>
    public static readonly FaultKind[] LeafFaults =
    [
        FaultKind.UnitVariant,
        FaultKind.MissingUnit,
        FaultKind.SentinelValue,
        FaultKind.ImplausibleValue,
        FaultKind.FloatNoise,
        FaultKind.ReducedDatePrecision,
        FaultKind.TrailingWhitespace,
        FaultKind.PlaceholderText,
        FaultKind.FreeTextCode,
        FaultKind.CodeSystemFallback,
    ];

    /// <summary>The golden model with <paramref name="faults"/> rated <paramref name="rate"/> on every kind they apply to.</summary>
    public static EffectiveModel WithFaults(double scale, double rate, params FaultKind[] faults) =>
        WithFaults(EngineRuns.GoldenModel, scale, [.. faults.SelectMany(fault => FaultCatalogue.Get(fault).AppliesTo.Select(kind => (fault, kind, rate)))]);

    /// <summary>The golden model with the given rates.</summary>
    public static EffectiveModel WithFaults(double scale, params (FaultKind Fault, ResourceKind Kind, double Rate)[] rates) =>
        WithFaults(EngineRuns.GoldenModel, scale, rates);

    /// <summary><paramref name="model"/> with the local code system canonical and exactly the given rates at <paramref name="scale"/>.</summary>
    public static EffectiveModel WithFaults(EffectiveModel model, double scale, params (FaultKind Fault, ResourceKind Kind, double Rate)[] rates)
    {
        JsonObject faults = [];
        foreach ((FaultKind fault, ResourceKind kind, double rate) in rates)
        {
            JsonObject byKind = (JsonObject?)faults[fault.ToString()] ?? [];
            byKind[ResourceKinds.Get(kind).Name] = rate;
            faults[fault.ToString()] = byKind;
        }

        // The messiness section is replaced, not merged, so the base model's own rates never leak in.
        JsonObject merged = model.Merged;
        ((JsonObject)merged["canonicals"]!)["localCodeSystem"] = LocalSystem;
        merged["messiness"] = new JsonObject { ["scale"] = scale, ["faults"] = faults };
        return ModelLoader.Load([new ModelLayer("faults", merged)]);
    }
}
