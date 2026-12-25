// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.Cohort.Tests.Learning;

namespace Ignixa.FhirFakes.Cohort.Tests.Verification;

/// <summary>
/// Engine-generated samples learned in process, shared by the verifier tests because each takes seconds to make: the
/// sample model is the shipped default at reduced densities with both measured providers at the correlated tier, so the
/// correlation and baseline checks compare real values rather than zeros. Samples are generated at the model's own
/// messiness (the default fault rates), as a real run is: the learner counts faults as rates and keeps faulted
/// values and copies out of every other section.
/// </summary>
internal static class VerifierSamples
{
    public const int Patients = 200;

    public const ulong Seed = 42;

    private const string SamplePatch = """
        {
          "volumes": { "chart": { "density": 0.05 }, "lab": { "density": 0.5 }, "medication": { "density": 0.5 } },
          "fidelity": { "labs": "correlated", "charting": "correlated" }
        }
        """;

    private const string CleanPatch = """{ "messiness": { "scale": 0 } }""";

    private static readonly Lazy<EffectiveModel> LazyModel = new(() => Patched(ModelLoader.LoadDefault(), SamplePatch));

    private static readonly Lazy<JsonObject> LazySample = new(() => Learn(Model, Model));

    public delegate bool RecordPredicate(ResourceKind kind, ReadOnlySpan<byte> json);

    private static readonly ConcurrentDictionary<double, Lazy<JsonObject>> ScaledLabsCache = new();

    /// <summary>The model the sample is generated from.</summary>
    public static EffectiveModel Model => LazyModel.Value;

    /// <summary>A fresh copy of the layer learned from a sample of <see cref="Model"/>.</summary>
    public static JsonObject Sample => (JsonObject)LazySample.Value.DeepClone();

    /// <summary>A fresh copy of the layer learned from a sample of <see cref="Model"/> with twice its lab density.</summary>
    public static JsonObject DoubledLabs => ScaledLabs(2);

    /// <summary>A fresh copy of the layer learned from a sample of <see cref="Model"/> with its lab density times <paramref name="factor"/>.</summary>
    public static JsonObject ScaledLabs(double factor)
    {
        Lazy<JsonObject> learned = ScaledLabsCache.GetOrAdd(factor, scale => new Lazy<JsonObject>(() =>
        {
            double density = Model.Model.Volumes.Lab!.Density * scale;
            var patch = new JsonObject { ["volumes"] = new JsonObject { ["lab"] = new JsonObject { ["density"] = density } } };
            return Learn(Patched(Model, patch.ToJsonString()), Model);
        }));
        return (JsonObject)learned.Value.DeepClone();
    }

    /// <summary><paramref name="model"/> at messiness scale 0: its clean base.</summary>
    public static EffectiveModel CleanBase(EffectiveModel model) => Patched(model, CleanPatch);

    public static EffectiveModel Patched(EffectiveModel model, string patchJson) =>
        ModelLoader.Load([new ModelLayer("base", model.Merged), new ModelLayer("patch", (JsonObject)JsonNode.Parse(patchJson)!)]);

    /// <summary>
    /// Generates patients [0, <paramref name="patients"/>) of <paramref name="generating"/> as a run does (each facility's
    /// reference resources first) and streams them, with no files, into a learner for <paramref name="expected"/>, whose
    /// kinds are the ones the engine writes under it; returns the learned layer and the records it observed.
    /// </summary>
    public static (JsonObject Layer, long Records) LearnInProcess(EffectiveModel generating, EffectiveModel expected, int patients, ulong seed) =>
        LearnInProcess(generating, expected, patients, seed, new LearnOptions(), ledger: null);

    /// <summary>
    /// As <see cref="LearnInProcess(EffectiveModel, EffectiveModel, int, ulong)"/>, learning under <paramref name="options"/>
    /// and recording every injected fault in <paramref name="ledger"/> when given.
    /// </summary>
    public static (JsonObject Layer, long Records) LearnInProcess(
        EffectiveModel generating, EffectiveModel expected, int patients, ulong seed, LearnOptions options, IFaultLedger? ledger)
    {
        var learner = ModelLearner.ForVerification(KindMap.ForEngine(expected), options, expected.Model);
        var writer = new LearningResourceWriter(learner);
        CohortEngine engine = CohortEngine.Create(generating, new EngineOptions(seed));
        int patientsPerFacility = generating.Model.Topology.PatientsPerFacility;
        for (long patient = 0; patient < patients; patient++)
        {
            if (patient % patientsPerFacility == 0)
            {
                engine.GenerateReference(patient / patientsPerFacility, writer);
            }

            engine.GeneratePatient(patient, writer, ledger);
        }

        return (learner.CompleteExact(), writer.Records);
    }

    /// <summary>The sample model's labs alone: every other volume group off.</summary>
    public static EffectiveModel LabsOnly { get; } = Patched(
        Model,
        new JsonObject
        {
            ["volumes"] = new JsonObject(new VolumesSection().Groups().Where(group => group.Name != "lab").Select(group => KeyValuePair.Create(group.Name, (JsonNode?)null))),
        }.ToJsonString());

    /// <summary>
    /// The layer learned to verify <paramref name="model"/> from <paramref name="patients"/> of its own patients without the
    /// records <paramref name="drops"/> accepts, as a run some lines were stripped from.
    /// </summary>
    public static JsonObject LearnWithout(EffectiveModel model, int patients, RecordPredicate drops)
    {
        var learner = ModelLearner.ForVerification(KindMap.ForEngine(model), new LearnOptions(), model.Model);
        var writer = new StrippingWriter(new LearningResourceWriter(learner), drops);
        CohortEngine engine = CohortEngine.Create(model, new EngineOptions(Seed));
        engine.GenerateReference(0, writer);
        for (long patient = 0; patient < patients; patient++)
        {
            engine.GeneratePatient(patient, writer);
        }

        return learner.CompleteExact();
    }

    /// <summary>
    /// Accepts every order, dispense and administration of the <c>items.drug</c> or <c>items.compound</c> entry coded
    /// <paramref name="code"/>: those coding it inline and the orders naming its facility catalog Medication.
    /// </summary>
    public static RecordPredicate PicksOf(EffectiveModel model, string code)
    {
        CompoundSpec? compound = model.Model.Items.Compound.Values.SingleOrDefault(compound => compound.Code == code);
        string id = compound is null
            ? ReferenceProvider.MedicationId(Seed, facility: 0, code)
            : ReferenceProvider.CompoundMedicationId(Seed, facility: 0, compound.Ingredients);
        byte[] medication = Encoding.UTF8.GetBytes($"\"Medication/{id}\"");
        byte[] coded = Encoding.UTF8.GetBytes($"\"code\":\"{code}\"");
        return (kind, json) =>
            kind is ResourceKind.MedicationRequest or ResourceKind.HospitalMedicationDispense or ResourceKind.HospitalMedicationAdministration
                or ResourceKind.EdMedicationDispense or ResourceKind.IcuMedicationAdministration
            && (json.IndexOf(coded) >= 0 || json.IndexOf(medication) >= 0);
    }
    private static JsonObject Learn(EffectiveModel generating, EffectiveModel expected) => LearnInProcess(generating, expected, Patients, Seed).Layer;

    private sealed class StrippingWriter(IResourceWriter target, RecordPredicate drops) : IResourceWriter
    {
        public void Write(ResourceKind kind, ReadOnlySpan<byte> resourceJson)
        {
            if (!drops(kind, resourceJson))
            {
                target.Write(kind, resourceJson);
            }
        }
    }
}
