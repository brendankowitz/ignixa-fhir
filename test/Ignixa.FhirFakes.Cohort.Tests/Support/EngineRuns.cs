// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>
/// Runs the engine over the frozen golden test model (<c>Goldens\golden-model.json</c>) so engine
/// tests never churn when the shipped default model is edited.
/// </summary>
internal static class EngineRuns
{
    /// <summary>The kinds the diagnoses provider emits, in enum order.</summary>
    public static readonly ResourceKind[] DiagnosisKinds =
    [
        ResourceKind.HospitalCondition,
        ResourceKind.EdCondition,
        ResourceKind.HospitalProcedure,
        ResourceKind.EdProcedure,
        ResourceKind.IcuProcedure,
    ];

    /// <summary>The kinds the medications provider emits, in enum order.</summary>
    public static readonly ResourceKind[] MedicationKinds =
    [
        ResourceKind.MedicationRequest,
        ResourceKind.HospitalMedicationDispense,
        ResourceKind.EdMedicationDispense,
        ResourceKind.EdMedicationStatement,
        ResourceKind.HospitalMedicationAdministration,
        ResourceKind.IcuMedicationAdministration,
    ];

    /// <summary>The kinds the microbiology provider emits, in enum order.</summary>
    public static readonly ResourceKind[] MicrobiologyKinds =
    [
        ResourceKind.MicrobiologySpecimen,
        ResourceKind.MicrobiologyTestObservation,
        ResourceKind.MicrobiologyOrganismObservation,
        ResourceKind.MicrobiologySusceptibilityObservation,
    ];

    /// <summary>The kinds the charting provider emits, in enum order.</summary>
    public static readonly ResourceKind[] ChartingKinds =
    [
        ResourceKind.EdObservation,
        ResourceKind.EdVitalSignsObservation,
        ResourceKind.IcuChartObservation,
        ResourceKind.IcuOutputObservation,
        ResourceKind.IcuProcedureDatetimeObservation,
    ];

    /// <summary>The kinds the encounters provider emits, in enum order.</summary>
    public static readonly ResourceKind[] EncounterKinds =
    [
        ResourceKind.HospitalEncounter,
        ResourceKind.EdEncounter,
        ResourceKind.IcuEncounter,
    ];

    /// <summary>Every per-patient kind, in enum order: every kind but the facility-scoped reference kinds.</summary>
    public static readonly ResourceKind[] PatientKinds =
    [
        ResourceKind.Patient,
        .. EncounterKinds,
        ResourceKind.LabSpecimen,
        ResourceKind.MicrobiologySpecimen,
        .. DiagnosisKinds,
        .. MedicationKinds,
        ResourceKind.LabObservation,
        ResourceKind.EdObservation,
        ResourceKind.EdVitalSignsObservation,
        ResourceKind.MicrobiologyTestObservation,
        ResourceKind.MicrobiologyOrganismObservation,
        ResourceKind.MicrobiologySusceptibilityObservation,
        ResourceKind.IcuChartObservation,
        ResourceKind.IcuOutputObservation,
        ResourceKind.IcuProcedureDatetimeObservation,
    ];

    /// <summary>The kinds <see cref="CohortEngine.GenerateReference"/> emits, in enum order.</summary>
    public static readonly ResourceKind[] ReferenceKinds =
    [
        ResourceKind.Organization,
        ResourceKind.Location,
        ResourceKind.MedicationCatalogEntry,
        ResourceKind.CompoundMedication,
    ];

    private static readonly Lazy<ModelLayer> GoldenLayer = new(() =>
        ModelLoader.ReadLayer("golden", File.ReadAllBytes(GoldenPath("golden-model.json"))));

    private static readonly Lazy<ModelLayer> FaultLayer = new(() =>
        ModelLoader.ReadLayer("golden-faults", File.ReadAllBytes(GoldenPath("golden-model-faults.json"))));

    public static EffectiveModel GoldenModel { get; } = ModelLoader.Load([GoldenLayer.Value]);

    /// <summary>
    /// The golden model with the fixed fault layer <c>Goldens\golden-model-faults.json</c>: every catalogued fault on every
    /// kind it applies to, at 0.1 except DroppedOptionalLink 1, FreeTextCode 0.5 and FloatNoise 0.2, so patient 2 shows all
    /// fifteen faults in a small golden.
    /// </summary>
    public static EffectiveModel FaultGoldenModel { get; } = ModelLoader.Load([GoldenLayer.Value, FaultLayer.Value]);

    public static string GoldenPath(string name) =>
        Path.Combine(RepoRoot.Find(), "test", "Ignixa.FhirFakes.Cohort.Tests", "Goldens", name);

    /// <summary>
    /// Loads <see cref="FaultGoldenModel"/> with <paramref name="patchJson"/> merged over it: a corpus with every fault, duplicate
    /// groups included, for the learner's order-independence tests.
    /// </summary>
    public static EffectiveModel FaultPatched(string patchJson) =>
        ModelLoader.Load([GoldenLayer.Value, FaultLayer.Value, new ModelLayer("patch", (JsonObject)JsonNode.Parse(patchJson)!)]);

    /// <summary>Loads the golden model with <paramref name="patchJson"/> merged over it.</summary>
    public static EffectiveModel Patched(string patchJson) =>
        ModelLoader.Load([GoldenLayer.Value, new ModelLayer("patch", (JsonObject)JsonNode.Parse(patchJson)!)]);

    /// <summary>Generates patients <paramref name="first"/> to <paramref name="end"/> (exclusive) with one engine into one writer.</summary>
    public static InMemoryResourceWriter Generate(EffectiveModel model, ulong seed, long first, long end)
    {
        CohortEngine engine = CohortEngine.Create(model, new EngineOptions(seed));
        var writer = new InMemoryResourceWriter();
        for (long i = first; i < end; i++)
        {
            engine.GeneratePatient(i, writer);
        }

        return writer;
    }

    /// <summary>
    /// Generates patients <paramref name="first"/> to <paramref name="end"/> (exclusive) as a run does: each facility's
    /// reference resources immediately before the facility's first patient, when that patient is in the range.
    /// </summary>
    public static InMemoryResourceWriter GenerateRun(EffectiveModel model, ulong seed, long first, long end)
    {
        CohortEngine engine = CohortEngine.Create(model, new EngineOptions(seed));
        int patientsPerFacility = model.Model.Topology.PatientsPerFacility;
        var writer = new InMemoryResourceWriter();
        for (long i = first; i < end; i++)
        {
            if (i % patientsPerFacility == 0)
            {
                engine.GenerateReference(i / patientsPerFacility, writer);
            }

            engine.GeneratePatient(i, writer);
        }

        return writer;
    }

    /// <summary>
    /// Generates <paramref name="patients"/> with one engine instance and renders each patient's output
    /// (every kind, in kind order) as one string, so runs compare patient by patient.
    /// </summary>
    public static string[] PerPatient(EffectiveModel model, ulong seed, Range patients)
    {
        (int offset, int length) = patients.GetOffsetAndLength(int.MaxValue);
        CohortEngine engine = CohortEngine.Create(model, new EngineOptions(seed));
        var output = new string[length];
        for (int i = 0; i < length; i++)
        {
            var writer = new InMemoryResourceWriter();
            engine.GeneratePatient(offset + i, writer);
            output[i] = Render(writer);
        }

        return output;
    }

    /// <summary>Renders every kind's NDJSON, each under a <c>## kind</c> header line.</summary>
    public static string Render(InMemoryResourceWriter writer)
    {
        var builder = new StringBuilder();
        foreach (ResourceKindInfo kind in ResourceKinds.All)
        {
            builder.Append("## ").Append(kind.Name).Append('\n').Append(writer.ToNdjson(kind.Kind));
        }

        return builder.ToString();
    }

    public static IEnumerable<JsonObject> Parse(InMemoryResourceWriter writer, ResourceKind kind) =>
        writer.Get(kind).Select(bytes => (JsonObject)JsonNode.Parse(bytes)!);
}
