// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// How one <c>volumes</c> group is realized: the encounter its count is drawn per (<see cref="Scope"/>, which also
/// picks the LOS bin), the kind whose resources carry its events, each referencing that encounter, and what one event is
/// among them. The providers draw counts through <see cref="StayVolume"/> by this table and the learner counts events
/// back by it, so the two cannot bin a group differently.
/// </summary>
/// <param name="Name">The group's property name in <c>volumes</c>.</param>
/// <param name="Scope">The encounter counted per, and so its LOS bin.</param>
/// <param name="Kind">The kind whose resources carry the events.</param>
/// <param name="Unit">What one event is among those resources.</param>
/// <param name="Select">Reads the group from a model's volumes.</param>
internal sealed record VolumeGroupDefinition(string Name, VolumeScope Scope, ResourceKind Kind, VolumeUnit Unit, Func<VolumesSection, VolumeGroup?> Select)
{
    public static VolumeGroupDefinition Lab { get; } =
        new("lab", VolumeScope.HospitalStay, ResourceKind.LabObservation, VolumeUnit.Specimen, volumes => volumes.Lab);

    public static VolumeGroupDefinition Chart { get; } =
        new("chart", VolumeScope.IcuStay, ResourceKind.IcuChartObservation, VolumeUnit.Round, volumes => volumes.Chart);

    public static VolumeGroupDefinition Diagnosis { get; } =
        new("diagnosis", VolumeScope.HospitalStay, ResourceKind.HospitalCondition, VolumeUnit.Resource, volumes => volumes.Diagnosis);

    public static VolumeGroupDefinition EdDiagnosis { get; } =
        new("edDiagnosis", VolumeScope.EdVisit, ResourceKind.EdCondition, VolumeUnit.Resource, volumes => volumes.EdDiagnosis);

    public static VolumeGroupDefinition Procedure { get; } =
        new("procedure", VolumeScope.HospitalStay, ResourceKind.HospitalProcedure, VolumeUnit.Resource, volumes => volumes.Procedure);

    public static VolumeGroupDefinition EdProcedure { get; } =
        new("edProcedure", VolumeScope.EdVisit, ResourceKind.EdProcedure, VolumeUnit.Resource, volumes => volumes.EdProcedure);

    public static VolumeGroupDefinition ProcedureEvent { get; } =
        new("procedureEvent", VolumeScope.IcuStay, ResourceKind.IcuProcedure, VolumeUnit.Resource, volumes => volumes.ProcedureEvent);

    public static VolumeGroupDefinition Medication { get; } =
        new("medication", VolumeScope.HospitalStay, ResourceKind.MedicationRequest, VolumeUnit.Resource, volumes => volumes.Medication);

    public static VolumeGroupDefinition EdMedication { get; } =
        new("edMedication", VolumeScope.EdVisit, ResourceKind.EdMedicationDispense, VolumeUnit.Resource, volumes => volumes.EdMedication);

    public static VolumeGroupDefinition EdMedicationStatement { get; } =
        new("edMedicationStatement", VolumeScope.EdVisit, ResourceKind.EdMedicationStatement, VolumeUnit.Resource, volumes => volumes.EdMedicationStatement);

    public static VolumeGroupDefinition IcuMedication { get; } =
        new("icuMedication", VolumeScope.IcuStay, ResourceKind.IcuMedicationAdministration, VolumeUnit.Resource, volumes => volumes.IcuMedication);

    public static VolumeGroupDefinition Microbiology { get; } =
        new("microbiology", VolumeScope.HospitalStay, ResourceKind.MicrobiologyTestObservation, VolumeUnit.Specimen, volumes => volumes.Microbiology);

    public static VolumeGroupDefinition Output { get; } =
        new("output", VolumeScope.IcuStay, ResourceKind.IcuOutputObservation, VolumeUnit.Round, volumes => volumes.Output);

    public static VolumeGroupDefinition DatetimeEvent { get; } =
        new("datetimeEvent", VolumeScope.IcuStay, ResourceKind.IcuProcedureDatetimeObservation, VolumeUnit.Resource, volumes => volumes.DatetimeEvent);

    public static VolumeGroupDefinition EdTriage { get; } =
        new("edTriage", VolumeScope.EdVisit, ResourceKind.EdObservation, VolumeUnit.Round, volumes => volumes.EdTriage);

    public static VolumeGroupDefinition EdVitalSigns { get; } =
        new("edVitalSigns", VolumeScope.EdVisit, ResourceKind.EdVitalSignsObservation, VolumeUnit.Round, volumes => volumes.EdVitalSigns);

    /// <summary>Every group, in <see cref="VolumesSection"/> document order.</summary>
    public static IReadOnlyList<VolumeGroupDefinition> All { get; } =
    [
        Lab, Chart, Diagnosis, EdDiagnosis, Procedure, EdProcedure, ProcedureEvent, Medication, EdMedication,
        EdMedicationStatement, IcuMedication, Microbiology, Output, DatetimeEvent, EdTriage, EdVitalSigns,
    ];

    /// <summary>The group's model path, e.g. <c>$.volumes.lab</c>.</summary>
    public string Path => ModelPath.Property("$.volumes", Name);
}
