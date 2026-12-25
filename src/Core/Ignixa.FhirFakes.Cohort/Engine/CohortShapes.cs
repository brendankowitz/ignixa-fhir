// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Terminology;

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// The emitter shapes of every kind the engine emits, built once per engine. Profiles and identifier systems come
/// from the model's patchable, neutral <c>canonicals</c>; each coded kind's code system is its catalog's
/// (<see cref="CatalogSystems"/>), since <c>items</c> are keyed by codes of it, and the other code systems and each charting
/// kind's observation category are constants here; a catalog entry naming its own <c>system</c> overrides its kind's for its
/// code. The ICU chart, output and datetime kinds share the chart
/// identifier system and the two ED observation kinds share the ED one; identifiers stay unique per system because the kind
/// is part of every identifier hash.
/// </summary>
internal sealed record CohortShapes(
    PatientShape Patient,
    EncounterShape Encounter,
    string HospitalEncounterProfile,
    string EdEncounterProfile,
    string IcuEncounterProfile,
    LabShape Lab,
    ChartShape Chart,
    ChartShape IcuOutput,
    ChartShape IcuDatetime,
    ChartShape EdTriage,
    ChartShape EdVitalSigns,
    ConditionShape HospitalCondition,
    ConditionShape EdCondition,
    ProcedureShape HospitalProcedure,
    ProcedureShape EdProcedure,
    ProcedureShape IcuProcedure,
    MedicationShape Medication,
    MicrobiologyShape Microbiology,
    ReferenceShape Reference)
{
    private const string PatientProfileKey = "patientProfile";
    private const string PatientIdentifierSystemKey = "patientIdentifierSystem";
    private const string EncounterIdentifierSystemKey = "encounterIdentifierSystem";
    private const string HospitalEncounterProfileKey = "hospitalEncounterProfile";
    private const string EdEncounterProfileKey = "edEncounterProfile";
    private const string IcuEncounterProfileKey = "icuEncounterProfile";
    private const string SpecimenProfileKey = "specimenProfile";
    private const string SpecimenIdentifierSystemKey = "specimenIdentifierSystem";
    private const string LabObservationProfileKey = "labObservationProfile";
    private const string LabObservationIdentifierSystemKey = "labObservationIdentifierSystem";
    private const string ChartObservationProfileKey = "chartObservationProfile";
    private const string ChartObservationIdentifierSystemKey = "chartObservationIdentifierSystem";
    private const string OrganizationProfileKey = "organizationProfile";
    private const string OrganizationIdentifierSystemKey = "organizationIdentifierSystem";
    private const string LocationProfileKey = "locationProfile";
    private const string MedicationProfileKey = "medicationProfile";
    private const string CompoundMedicationProfileKey = "compoundMedicationProfile";
    private const string ConditionIdentifierSystemKey = "conditionIdentifierSystem";
    private const string HospitalConditionProfileKey = "hospitalConditionProfile";
    private const string EdConditionProfileKey = "edConditionProfile";
    private const string ProcedureIdentifierSystemKey = "procedureIdentifierSystem";
    private const string HospitalProcedureProfileKey = "hospitalProcedureProfile";
    private const string EdProcedureProfileKey = "edProcedureProfile";
    private const string IcuProcedureProfileKey = "icuProcedureProfile";
    private const string MedicationRequestProfileKey = "medicationRequestProfile";
    private const string HospitalMedicationDispenseProfileKey = "hospitalMedicationDispenseProfile";
    private const string EdMedicationDispenseProfileKey = "edMedicationDispenseProfile";
    private const string EdMedicationStatementProfileKey = "edMedicationStatementProfile";
    private const string HospitalMedicationAdministrationProfileKey = "hospitalMedicationAdministrationProfile";
    private const string IcuMedicationAdministrationProfileKey = "icuMedicationAdministrationProfile";
    private const string MicrobiologySpecimenProfileKey = "microbiologySpecimenProfile";
    private const string MicrobiologyTestObservationProfileKey = "microbiologyTestObservationProfile";
    private const string MicrobiologyOrganismObservationProfileKey = "microbiologyOrganismObservationProfile";
    private const string MicrobiologySusceptibilityObservationProfileKey = "microbiologySusceptibilityObservationProfile";
    private const string MedicationRequestIdentifierSystemKey = "medicationRequestIdentifierSystem";
    private const string MedicationDispenseIdentifierSystemKey = "medicationDispenseIdentifierSystem";
    private const string MedicationStatementIdentifierSystemKey = "medicationStatementIdentifierSystem";
    private const string MedicationAdministrationIdentifierSystemKey = "medicationAdministrationIdentifierSystem";
    private const string MicrobiologySpecimenIdentifierSystemKey = "microbiologySpecimenIdentifierSystem";
    private const string MicrobiologyObservationIdentifierSystemKey = "microbiologyObservationIdentifierSystem";
    private const string LocationIdentifierSystemKey = "locationIdentifierSystem";
    private const string MedicationIdentifierSystemKey = "medicationIdentifierSystem";
    private const string IcuOutputObservationProfileKey = "icuOutputObservationProfile";
    private const string IcuProcedureDatetimeObservationProfileKey = "icuProcedureDatetimeObservationProfile";
    private const string EdObservationProfileKey = "edObservationProfile";
    private const string EdVitalSignsObservationProfileKey = "edVitalSignsObservationProfile";
    private const string EdObservationIdentifierSystemKey = "edObservationIdentifierSystem";

    /// <summary>
    /// The canonical of the run's local code system, which <see cref="DataQuality.FaultKind.CodeSystemFallback"/> writes codes
    /// in. Optional: a model must define it only while it can inject that fault.
    /// </summary>
    public const string LocalCodeSystemKey = "localCodeSystem";


    private const string SpecimenTypeSystem = "http://terminology.hl7.org/CodeSystem/v2-0487";
    private const string EncounterPrioritySystem = "http://terminology.hl7.org/CodeSystem/v3-ActPriority";
    private const string HospitalServiceSystem = "http://terminology.hl7.org/CodeSystem/v2-0069";
    private const string AdmitSourceSystem = EncounterTerminology.AdmitSourceSystem;
    private const string DischargeDispositionSystem = EncounterTerminology.DischargeDispositionSystem;


    // Codes of http://terminology.hl7.org/CodeSystem/observation-category.
    private const string VitalSignsCategory = "vital-signs";
    private const string ExamCategory = "exam";
    private const string ProcedureCategory = "procedure";
    private const string SurveyCategory = "survey";

    /// <summary>
    /// Gets the canonical of the run's local code system (<see cref="LocalCodeSystemKey"/>), or null when the model has none.
    /// </summary>
    public string? LocalCodeSystem { get; init; }

    /// <summary>
    /// Gets the <c>meta.profile</c> the engine writes on every resource of <paramref name="kind"/>.
    /// </summary>
    public string ProfileOf(ResourceKind kind) => kind switch
    {
        ResourceKind.Organization => Reference.OrganizationProfile,
        ResourceKind.Location => Reference.LocationProfile,
        ResourceKind.MedicationCatalogEntry => Reference.MedicationProfile,
        ResourceKind.CompoundMedication => Reference.CompoundMedicationProfile,
        ResourceKind.Patient => Patient.Profile,
        ResourceKind.HospitalEncounter => HospitalEncounterProfile,
        ResourceKind.EdEncounter => EdEncounterProfile,
        ResourceKind.IcuEncounter => IcuEncounterProfile,
        ResourceKind.LabSpecimen => Lab.SpecimenProfile,
        ResourceKind.MicrobiologySpecimen => Microbiology.SpecimenProfile,
        ResourceKind.HospitalCondition => HospitalCondition.Profile,
        ResourceKind.EdCondition => EdCondition.Profile,
        ResourceKind.HospitalProcedure => HospitalProcedure.Profile,
        ResourceKind.EdProcedure => EdProcedure.Profile,
        ResourceKind.IcuProcedure => IcuProcedure.Profile,
        ResourceKind.MedicationRequest => Medication.RequestProfile,
        ResourceKind.HospitalMedicationDispense => Medication.HospitalDispenseProfile,
        ResourceKind.EdMedicationDispense => Medication.EdDispenseProfile,
        ResourceKind.EdMedicationStatement => Medication.EdStatementProfile,
        ResourceKind.HospitalMedicationAdministration => Medication.HospitalAdministrationProfile,
        ResourceKind.IcuMedicationAdministration => Medication.IcuAdministrationProfile,
        ResourceKind.LabObservation => Lab.ObservationProfile,
        ResourceKind.EdObservation => EdTriage.Profile,
        ResourceKind.EdVitalSignsObservation => EdVitalSigns.Profile,
        ResourceKind.MicrobiologyTestObservation => Microbiology.TestProfile,
        ResourceKind.MicrobiologyOrganismObservation => Microbiology.OrganismProfile,
        ResourceKind.MicrobiologySusceptibilityObservation => Microbiology.SusceptibilityProfile,
        ResourceKind.IcuChartObservation => Chart.Profile,
        ResourceKind.IcuOutputObservation => IcuOutput.Profile,
        ResourceKind.IcuProcedureDatetimeObservation => IcuDatetime.Profile,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unmapped resource kind."),
    };

    /// <summary>
    /// Builds the shapes from <paramref name="canonicals"/>.
    /// </summary>
    /// <exception cref="ModelValidationException">A required canonical is missing; every missing key is
    /// reported at <c>$.canonicals.&lt;key&gt;</c>, in ordinal key order.</exception>
    public static CohortShapes FromCanonicals(IReadOnlyDictionary<string, string> canonicals)
    {
        ArgumentNullException.ThrowIfNull(canonicals);
        List<string> missing = [];

        string Get(string key)
        {
            if (canonicals.TryGetValue(key, out string? url))
            {
                return url;
            }

            missing.Add(key);
            return string.Empty;
        }

        var patient = new PatientShape(Get(PatientProfileKey), Get(PatientIdentifierSystemKey));
        var encounter = new EncounterShape(
            Get(EncounterIdentifierSystemKey), CodeSystems.SnomedCt, HospitalServiceSystem, EncounterPrioritySystem, AdmitSourceSystem, DischargeDispositionSystem);
        string hospital = Get(HospitalEncounterProfileKey);
        string ed = Get(EdEncounterProfileKey);
        string icu = Get(IcuEncounterProfileKey);
        var lab = new LabShape(
            Get(SpecimenProfileKey),
            Get(SpecimenIdentifierSystemKey),
            SpecimenTypeSystem,
            Get(LabObservationProfileKey),
            Get(LabObservationIdentifierSystemKey),
            CatalogSystems.StandardOf("lab"));
        string chartSystem = Get(ChartObservationIdentifierSystemKey);
        var chart = new ChartShape(Get(ChartObservationProfileKey), chartSystem, CatalogSystems.StandardOf("chart"), VitalSignsCategory);
        var icuOutput = new ChartShape(Get(IcuOutputObservationProfileKey), chartSystem, CatalogSystems.StandardOf("output"), ExamCategory);
        var icuDatetime = new ChartShape(Get(IcuProcedureDatetimeObservationProfileKey), chartSystem, CatalogSystems.StandardOf("datetimeEvent"), ProcedureCategory);
        string edSystem = Get(EdObservationIdentifierSystemKey);
        var edTriage = new ChartShape(Get(EdObservationProfileKey), edSystem, CatalogSystems.StandardOf("edTriage"), SurveyCategory);
        var edVitalSigns = new ChartShape(Get(EdVitalSignsObservationProfileKey), edSystem, CatalogSystems.StandardOf("edVitalSigns"), VitalSignsCategory);
        string conditionSystem = Get(ConditionIdentifierSystemKey);
        var hospitalCondition = new ConditionShape(Get(HospitalConditionProfileKey), conditionSystem, CatalogSystems.StandardOf("diagnosis"));
        var edCondition = new ConditionShape(Get(EdConditionProfileKey), conditionSystem, CatalogSystems.StandardOf("diagnosis"));
        string procedureSystem = Get(ProcedureIdentifierSystemKey);
        var hospitalProcedure = new ProcedureShape(Get(HospitalProcedureProfileKey), procedureSystem, CatalogSystems.StandardOf("procedure"));
        var edProcedure = new ProcedureShape(Get(EdProcedureProfileKey), procedureSystem, CatalogSystems.StandardOf("edProcedure"));
        var icuProcedure = new ProcedureShape(Get(IcuProcedureProfileKey), procedureSystem, CatalogSystems.StandardOf("icuProcedure"));
        var medication = new MedicationShape(
            Get(MedicationRequestProfileKey),
            Get(HospitalMedicationDispenseProfileKey),
            Get(EdMedicationDispenseProfileKey),
            Get(EdMedicationStatementProfileKey),
            Get(HospitalMedicationAdministrationProfileKey),
            Get(IcuMedicationAdministrationProfileKey),
            Get(MedicationRequestIdentifierSystemKey),
            Get(MedicationDispenseIdentifierSystemKey),
            Get(MedicationStatementIdentifierSystemKey),
            Get(MedicationAdministrationIdentifierSystemKey));
        var microbiology = new MicrobiologyShape(
            Get(MicrobiologySpecimenProfileKey),
            Get(MicrobiologyTestObservationProfileKey),
            Get(MicrobiologyOrganismObservationProfileKey),
            Get(MicrobiologySusceptibilityObservationProfileKey),
            Get(MicrobiologySpecimenIdentifierSystemKey),
            SpecimenTypeSystem,
            Get(MicrobiologyObservationIdentifierSystemKey));
        var reference = new ReferenceShape(
            Get(OrganizationProfileKey),
            Get(OrganizationIdentifierSystemKey),
            Get(LocationProfileKey),
            Get(LocationIdentifierSystemKey),
            Get(MedicationProfileKey),
            Get(CompoundMedicationProfileKey),
            Get(MedicationIdentifierSystemKey));

        if (missing.Count > 0)
        {
            throw new ModelValidationException(
            [
                .. missing.Order(StringComparer.Ordinal).Select(key => new ModelError(
                    ModelPath.Property("$.canonicals", key),
                    $"The engine requires canonical '{key}' (an absolute URI) but the model does not define it.")),
            ]);
        }

        return new CohortShapes(
            patient,
            encounter,
            hospital,
            ed,
            icu,
            lab,
            chart,
            icuOutput,
            icuDatetime,
            edTriage,
            edVitalSigns,
            hospitalCondition,
            edCondition,
            hospitalProcedure,
            edProcedure,
            icuProcedure,
            medication,
            microbiology,
            reference)
        {
            LocalCodeSystem = canonicals.GetValueOrDefault(LocalCodeSystemKey),
        };
    }
}
