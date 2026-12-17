// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
using System.Text.Json.Serialization;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// How stays are shaped: how many, how long, through the ED or the ICU, and how patients group into facilities.
/// </summary>
public sealed record TopologySection
{
    private readonly IReadOnlyDictionary<string, LosBin> _losBins = ModelCollections.EmptyMap<LosBin>();
    private readonly IReadOnlyDictionary<string, UnitSpec> _units = ModelCollections.EmptyMap<UnitSpec>();

    /// <summary>Hospital stays per patient (numeric, at least 1).</summary>
    public DistributionSpec StaysPerPatient { get; init; } = null!;

    /// <summary>Hospital length of stay in fractional days (numeric, at least 0).</summary>
    public DistributionSpec LosDays { get; init; } = null!;

    /// <summary>
    /// Length-of-stay bins keyed by name; volumes are conditioned on them. Exactly one bin is open-ended
    /// and the bounded bins have distinct positive bounds, so ordering by bound gives a partition of [0, ∞).
    /// </summary>
    public IReadOnlyDictionary<string, LosBin> LosBins { get => _losBins; init => _losBins = ModelCollections.SortedMap(value); }

    /// <summary>Share of hospital stays that arrive through the emergency department, in [0, 1].</summary>
    [JsonRequired]
    public double EdShare { get; init; }

    /// <summary>Share of hospital stays with an ICU stay, in [0, 1].</summary>
    [JsonRequired]
    public double IcuShare { get; init; }

    /// <summary>ICU length of stay in fractional days (numeric, at least 0); the sampler keeps it within the hospital stay.</summary>
    public DistributionSpec IcuLosDays { get; init; } = null!;

    /// <summary>Consecutive patients per facility (at least 1); patient i belongs to facility i / patientsPerFacility.</summary>
    [JsonRequired]
    public int PatientsPerFacility { get; init; }

    /// <summary>The care units of every facility, keyed by a stable unit key; absent means a facility has only its building.</summary>
    public IReadOnlyDictionary<string, UnitSpec> Units { get => _units; init => _units = ModelCollections.SortedMap(value); }

    /// <summary>
    /// Admit sources of hospital stays that do not arrive through the ED (categorical over
    /// <c>http://terminology.hl7.org/CodeSystem/admit-source</c> codes other than <c>emd</c>, which ED arrivals get);
    /// absent for no admit source on any stay.
    /// </summary>
    public DistributionSpec? AdmitSource { get; init; }

    /// <summary>
    /// Discharge dispositions of hospital stays (categorical over <c>http://terminology.hl7.org/CodeSystem/discharge-disposition</c>
    /// codes other than <c>exp</c>, which the last stay of a patient who dies gets); absent for no disposition on any stay.
    /// </summary>
    public DistributionSpec? DischargeDisposition { get; init; }
}
