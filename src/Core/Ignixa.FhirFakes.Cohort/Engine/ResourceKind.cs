// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// The 30 kinds of resource the acute-care cohort emits, named by clinical role. Values are frozen
/// (they feed deterministic keys) and their order is dependency order: a kind never references a
/// kind with a higher value, apart from a microbiology culture's and organism's <c>hasMember</c>, which list the organisms
/// and susceptibilities grouped under them (<see cref="TruncatingResourceWriter"/> keeps or drops the three microbiology
/// result kinds together, so a capped patient has no dangling reference).
/// </summary>
public enum ResourceKind
{
    /// <summary>The hospital organization.</summary>
    Organization = 0,

    /// <summary>Wards and units within the hospital.</summary>
    Location = 1,

    /// <summary>Formulary medications.</summary>
    MedicationCatalogEntry = 2,

    /// <summary>Medications mixed from several ingredients.</summary>
    CompoundMedication = 3,

    /// <summary>Patients.</summary>
    Patient = 4,

    /// <summary>Inpatient hospital stays.</summary>
    HospitalEncounter = 5,

    /// <summary>Emergency department visits.</summary>
    EdEncounter = 6,

    /// <summary>ICU stays within a hospital stay.</summary>
    IcuEncounter = 7,

    /// <summary>Specimens drawn for laboratory tests.</summary>
    LabSpecimen = 8,

    /// <summary>Specimens drawn for microbiology cultures.</summary>
    MicrobiologySpecimen = 9,

    /// <summary>Diagnoses coded for a hospital stay.</summary>
    HospitalCondition = 10,

    /// <summary>Diagnoses coded for an emergency department visit.</summary>
    EdCondition = 11,

    /// <summary>Procedures coded for a hospital stay.</summary>
    HospitalProcedure = 12,

    /// <summary>Procedures performed in the emergency department.</summary>
    EdProcedure = 13,

    /// <summary>Procedures performed in the ICU.</summary>
    IcuProcedure = 14,

    /// <summary>Medication orders.</summary>
    MedicationRequest = 15,

    /// <summary>Medication dispenses by the hospital pharmacy.</summary>
    HospitalMedicationDispense = 16,

    /// <summary>Medication dispenses in the emergency department.</summary>
    EdMedicationDispense = 17,

    /// <summary>Medication reconciliation statements taken in the emergency department.</summary>
    EdMedicationStatement = 18,

    /// <summary>Medication administrations on hospital wards.</summary>
    HospitalMedicationAdministration = 19,

    /// <summary>Medication administrations in the ICU.</summary>
    IcuMedicationAdministration = 20,

    /// <summary>Laboratory results.</summary>
    LabObservation = 21,

    /// <summary>Emergency department triage and assessment observations.</summary>
    EdObservation = 22,

    /// <summary>Emergency department vital signs.</summary>
    EdVitalSignsObservation = 23,

    /// <summary>Microbiology test results.</summary>
    MicrobiologyTestObservation = 24,

    /// <summary>Organisms grown in a microbiology culture.</summary>
    MicrobiologyOrganismObservation = 25,

    /// <summary>Antibiotic susceptibilities of a grown organism.</summary>
    MicrobiologySusceptibilityObservation = 26,

    /// <summary>ICU charted observations.</summary>
    IcuChartObservation = 27,

    /// <summary>ICU fluid outputs.</summary>
    IcuOutputObservation = 28,

    /// <summary>ICU procedure events, each recorded as a single date and time.</summary>
    IcuProcedureDatetimeObservation = 29,
}
