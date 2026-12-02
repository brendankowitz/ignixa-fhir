// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Cohort.Providers;

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// Generates the acute-care cohort one patient at a time. A patient's output is a pure function of
/// (<see cref="CohortInfo.EngineVersion"/>, the effective model, the seed, the patient index): it does not depend on
/// which other patients this instance generated, or in what order.
/// </summary>
/// <remarks>
/// <para>
/// An instance is not thread-safe: it owns one scratch buffer that every resource is emitted into before being
/// handed to the <see cref="IResourceWriter"/>. Create one engine per worker; construction builds the skeleton
/// sampler, shapes, emitters and providers once, so it is the expensive step.
/// </para>
/// <para>
/// An engine from <see cref="Create(EffectiveModel, EngineOptions)"/> applies no overlays. Overlay runs (through the
/// <c>ignixa-cohort</c> tool) still sample every skeleton from the base model and change only the patients an overlay
/// selects: a patient no overlay selects takes exactly the path it takes without overlays, so its bytes are unchanged.
/// </para>
/// </remarks>
public sealed class CohortEngine
{
    private const int InitialBufferBytes = 4096;
    private const string PatientLocalKey = "patient";

    private readonly ulong _seed;
    private readonly OverlaySelector _overlays;
    private readonly SkeletonSampler _sampler;
    private readonly ReferenceProvider _reference;
    private readonly int _patientsPerFacility;
    private readonly ArrayBufferWriter<byte> _buffer = new(InitialBufferBytes);

    // Indexed by overlay selection mask: what generates a patient of that combination. The base (0) is built up front, the
    // others the first time a patient needs them; at most 2^(overlay count) entries.
    private readonly Variant?[] _variants;

    private CohortEngine(OverlaySelector overlays, EngineOptions options)
    {
        _seed = options.Seed;
        _overlays = overlays;
        Options = options;
        EffectiveModel model = overlays.Base;
        _sampler = new SkeletonSampler(model);
        _reference = ProviderCatalog.CreateReference(model);
        _patientsPerFacility = model.Model.Topology.PatientsPerFacility;
        _variants = new Variant?[1 << overlays.Overlays.Count];
        _variants[0] = CreateVariant(0);
    }

    /// <summary>The base model this engine generates from (without overlays).</summary>
    internal EffectiveModel Model => _overlays.Base;

    /// <summary>The run's overlays over <see cref="Model"/>; with <see cref="Options"/>, enough to build an identical engine.</summary>
    internal OverlaySelector Overlays => _overlays;

    /// <summary>The hash manifests record for this engine's output: the model's, or with overlays <see cref="OverlaySelector.Hash"/>.</summary>
    internal string ModelHash => _overlays.Hash;

    /// <summary>The options this engine was created with.</summary>
    internal EngineOptions Options { get; }

    /// <summary>
    /// Builds an engine for <paramref name="model"/> and <paramref name="options"/>.
    /// </summary>
    /// <exception cref="ModelValidationException">The model lacks something the engine requires, such as a
    /// canonical an emitter needs; every problem is reported by JSONPath.</exception>
    public static CohortEngine Create(EffectiveModel model, EngineOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);
        return new CohortEngine(OverlaySelector.Create(model, [], tail: null), options);
    }

    /// <summary>
    /// Builds an engine for the base model and overlays of <paramref name="overlays"/> and <paramref name="options"/>. Cheap
    /// next to <see cref="Create(EffectiveModel, EngineOptions)"/>: the selector already holds every combination's providers.
    /// </summary>
    internal static CohortEngine Create(OverlaySelector overlays, EngineOptions options)
    {
        ArgumentNullException.ThrowIfNull(overlays);
        ArgumentNullException.ThrowIfNull(options);
        return new CohortEngine(overlays, options);
    }

    /// <summary>
    /// Returns the id of patient <paramref name="patientIndex"/>'s Patient resource under <paramref name="seed"/>,
    /// without generating the patient.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="patientIndex"/> is negative.</exception>
    public static string PatientId(ulong seed, long patientIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(patientIndex);
        return DeterministicIds.Derive(seed, ResourceKind.Patient, patientIndex, PatientLocalKey);
    }

    /// <summary>
    /// Generates every resource of patient <paramref name="patientIndex"/> into <paramref name="writer"/>, provider by
    /// provider in catalog order, each resource as one compact JSON object, and records every fault injected into the
    /// written output to <paramref name="ledger"/>, when given. Under a heavy-tail cap
    /// (<see cref="VolumesSection.MaxResourcesPerPatient"/>) a patient above the cap keeps its parents and loses trailing
    /// child resources, as the cap documents; the patient is then generated twice, once to count and once to write.
    /// </summary>
    /// <param name="patientIndex">The patient to generate; non-negative.</param>
    /// <param name="writer">Receives the patient's resources.</param>
    /// <param name="ledger">
    /// Receives each fault of a resource right after <paramref name="writer"/> takes the resource, and only for resources
    /// actually written: under the cap, the faults of the trailing resources it drops are not recorded, including those of
    /// a duplicate's copy. A ledger never changes the output; null records nothing.
    /// </param>
    /// <returns>How many resources the cap dropped from this patient; 0 without a cap or below it.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="patientIndex"/> is negative.</exception>
    public long GeneratePatient(long patientIndex, IResourceWriter writer, IFaultLedger? ledger = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        string patientId = PatientId(_seed, patientIndex);

        // A writer or provider that threw during the previous patient may have left a partial resource behind.
        _buffer.ResetWrittenCount();
        PatientSkeleton skeleton = _sampler.Sample(_seed, patientIndex);
        int mask = _overlays.Select(_seed, skeleton);
        Variant variant = _variants[mask] ??= CreateVariant(mask);
        var patient = new PatientContext(_seed, patientIndex, patientId, variant.Model, skeleton, _buffer, variant.Messiness, ledger);
        if (variant.Model.Model.Volumes.MaxResourcesPerPatient is not { } cap)
        {
            Generate(variant, patient, writer);
            return 0;
        }

        // Output is a pure function of the patient, so the second pass repeats the first exactly. Counting records nothing.
        var counts = new NullResourceWriter();
        Generate(variant, new PatientContext(_seed, patientIndex, patientId, variant.Model, skeleton, _buffer, variant.Messiness), counts);
        if (counts.TotalResources <= cap)
        {
            Generate(variant, patient, writer);
            return 0;
        }

        TruncatingResourceWriter truncating = TruncatingResourceWriter.ForCap(counts, cap, writer, ledger);
        Generate(variant, new PatientContext(_seed, patientIndex, patientId, variant.Model, skeleton, _buffer, variant.Messiness, ledger is null ? null : truncating), truncating);
        return truncating.Dropped;
    }

    /// <summary>
    /// Returns the facility patient <paramref name="patientIndex"/> belongs to:
    /// <c>floor(patientIndex / topology.patientsPerFacility)</c>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="patientIndex"/> is negative.</exception>
    public long FacilityOf(long patientIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(patientIndex);
        return FacilityMath.Of(patientIndex, _patientsPerFacility);
    }

    /// <summary>
    /// Returns how many facilities patients <c>[0, <paramref name="patients"/>)</c> belong to:
    /// <c>ceil(patients / topology.patientsPerFacility)</c>, so 0 for no patients. Patient <c>i</c> is its facility's
    /// first patient exactly when <c>FacilityCount(i) == FacilityOf(i)</c>: the patients before it belong only to
    /// earlier facilities.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="patients"/> is negative.</exception>
    public long FacilityCount(long patients)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(patients);
        return FacilityMath.Count(patients, _patientsPerFacility);
    }

    /// <summary>
    /// Generates facility <paramref name="facilityIndex"/>'s reference resources into <paramref name="writer"/>: its
    /// Organization, its Locations (the building and every <c>topology.units</c> entry) and its medication catalog
    /// (every <c>items.drug</c> and <c>items.compound</c> entry), each resource as one compact JSON object. The output
    /// is a pure function of the model, the seed and the facility index. A run emits each facility once, with the
    /// facility's first patient.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="facilityIndex"/> is negative.</exception>
    public void GenerateReference(long facilityIndex, IResourceWriter writer)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(facilityIndex);
        ArgumentNullException.ThrowIfNull(writer);

        // A writer that threw during the previous call may have left a partial resource behind.
        _buffer.ResetWrittenCount();
        _reference.Generate(_seed, facilityIndex, _buffer, writer);
    }

    private static void Generate(Variant variant, PatientContext patient, IResourceWriter writer)
    {
        foreach (ICohortProvider provider in variant.Providers)
        {
            provider.Generate(patient, writer);
        }
    }

    private Variant CreateVariant(int mask)
    {
        EffectiveModel model = _overlays.ModelFor(mask);
        return new Variant(model, _overlays.ProvidersFor(mask), new MessinessContext(_seed, model));
    }

    /// <summary>What generates the patients of one overlay combination: its model, providers and fault decisions.</summary>
    private sealed record Variant(EffectiveModel Model, IReadOnlyList<ICohortProvider> Providers, MessinessContext Messiness);
}
