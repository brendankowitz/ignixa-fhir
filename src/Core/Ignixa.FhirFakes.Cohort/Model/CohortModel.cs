// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
using System.Text.Json;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// The cohort model: every number the providers sample from, as one immutable document. Instances
/// come from <see cref="ModelLoader"/>, which merges the layers, deserializes and validates them;
/// in such an instance every non-nullable member is set. Keyed maps are immutable and ordinal-sorted.
/// </summary>
public sealed record CohortModel
{
    private readonly IReadOnlyDictionary<string, string> _canonicals = ModelCollections.EmptyMap<string>();
    private readonly IReadOnlyDictionary<string, ChainSpec> _chains = ModelCollections.EmptyMap<ChainSpec>();
    private readonly IReadOnlyDictionary<string, PanelSpec> _panels = ModelCollections.EmptyMap<PanelSpec>();
    private readonly IReadOnlyDictionary<string, BaselineSpec> _baselines = ModelCollections.EmptyMap<BaselineSpec>();
    private readonly IReadOnlyDictionary<string, JsonElement> _support = ModelCollections.EmptyMap<JsonElement>();

    /// <summary>Format version of the document; this engine reads version 1 only.</summary>
    public int ModelVersion { get; init; }

    /// <summary>The cohort flavor; must be <see cref="CohortInfo.FlavorName"/>.</summary>
    public string Flavor { get; init; } = null!;

    /// <summary>Canonical URLs (identifier systems, profiles) keyed by role; absolute URIs, patchable.</summary>
    public IReadOnlyDictionary<string, string> Canonicals { get => _canonicals; init => _canonicals = ModelCollections.SortedMap(value); }

    /// <summary>Who the patients are.</summary>
    public PopulationSection Population { get; init; } = null!;

    /// <summary>When things happen.</summary>
    public TimelineSection Timeline { get; init; } = null!;

    /// <summary>How stays are shaped.</summary>
    public TopologySection Topology { get; init; } = null!;

    /// <summary>How many leaf resources each stay produces.</summary>
    public VolumesSection Volumes { get; init; } = new();

    /// <summary>Linked resource chains keyed by chain name.</summary>
    public IReadOnlyDictionary<string, ChainSpec> Chains { get => _chains; init => _chains = ModelCollections.SortedMap(value); }

    /// <summary>Item catalogs keyed by code.</summary>
    public ItemsSection Items { get; init; } = new();

    /// <summary>Lab panels keyed by panel name.</summary>
    public IReadOnlyDictionary<string, PanelSpec> Panels { get => _panels; init => _panels = ModelCollections.SortedMap(value); }

    /// <summary>Per-patient variance components keyed by item code.</summary>
    public IReadOnlyDictionary<string, BaselineSpec> Baselines { get => _baselines; init => _baselines = ModelCollections.SortedMap(value); }

    /// <summary>Fault rates and the overall messiness dial.</summary>
    public MessinessSection Messiness { get; init; } = new();

    /// <summary>Fidelity tier per provider.</summary>
    public FidelitySection Fidelity { get; init; } = new();

    /// <summary>Systematic, non-random quirks.</summary>
    public QuirksSection Quirks { get; init; } = new();

    /// <summary>Free-form provenance: what each section was estimated or authored from. Never read by providers.</summary>
    public IReadOnlyDictionary<string, JsonElement> Support { get => _support; init => _support = ModelCollections.SortedMap(value); }
}
