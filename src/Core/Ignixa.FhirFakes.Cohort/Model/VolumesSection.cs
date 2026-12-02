// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// How many leaf resources each stay produces, per volume group. A group that is absent produces nothing.
/// </summary>
public sealed record VolumesSection
{
    /// <summary>Heavy-tail cap on resources per patient (at least 1); <see langword="null"/> for no cap.</summary>
    /// <remarks>
    /// A patient above the cap keeps its Patient and encounters and loses the trailing resources of its leaf-most kinds:
    /// kinds are emptied from the end of emission order in descending <see cref="Engine.ResourceKind"/> order (ICU
    /// datetime, output and chart observations, susceptibilities, organisms, cultures, ED observations, lab results,
    /// medication events and orders, procedures, conditions, then specimens) until the patient fits. A kind references
    /// kinds of higher value only through the microbiology results' <c>hasMember</c>, so the cultures, organisms and
    /// susceptibilities are kept or dropped together: when any of them loses a resource all three are emptied. No kept
    /// resource references a dropped one, and every kind keeps a prefix of its resources. Facility reference resources are not counted. A patient whose Patient and encounters alone exceed
    /// the cap keeps exactly those. Dropped resources are counted per patient (see
    /// <see cref="Engine.CohortEngine.GeneratePatient"/>); enforcing a cap generates each patient twice. What a truncated
    /// patient keeps depends on every provider's counts, so for such patients a change to one provider's section can change
    /// another's output (guarantee 5 holds only for patients the cap leaves whole).
    /// </remarks>
    public long? MaxResourcesPerPatient { get; init; }

    /// <summary>Lab draws (one specimen each) per hospital stay.</summary>
    public VolumeGroup? Lab { get; init; }

    /// <summary>ICU charting rounds per ICU stay, keyed by the ICU segment's LOS bin; each round charts every <c>items.chart</c> entry once.</summary>
    public VolumeGroup? Chart { get; init; }

    /// <summary>Coded diagnoses per hospital stay, keyed by the stay's LOS bin; codes come from <c>items.diagnosis</c>.</summary>
    public VolumeGroup? Diagnosis { get; init; }

    /// <summary>Coded diagnoses per ED visit, keyed by the LOS bin of the hospital stay the visit leads to; codes come from <c>items.diagnosis</c>.</summary>
    public VolumeGroup? EdDiagnosis { get; init; }

    /// <summary>Coded procedures per hospital stay, keyed by the stay's LOS bin; codes come from <c>items.procedure</c>.</summary>
    public VolumeGroup? Procedure { get; init; }

    /// <summary>Procedures per ED visit, keyed by the LOS bin of the hospital stay the visit leads to; codes come from <c>items.edProcedure</c>.</summary>
    public VolumeGroup? EdProcedure { get; init; }

    /// <summary>ICU procedure events per ICU stay, keyed by the ICU segment's LOS bin; codes come from <c>items.icuProcedure</c>.</summary>
    public VolumeGroup? ProcedureEvent { get; init; }

    /// <summary>
    /// Medication orders per hospital stay, keyed by the stay's LOS bin; each picks a drug or compound of the formulary
    /// (<c>items.drug</c>, <c>items.compound</c>) and may chain to dispenses and administrations (<c>chains</c>).
    /// </summary>
    public VolumeGroup? Medication { get; init; }

    /// <summary>Standalone ED medication dispenses per ED visit, keyed by the LOS bin of the stay the visit leads to; from the formulary.</summary>
    public VolumeGroup? EdMedication { get; init; }

    /// <summary>Home medications recorded per ED visit, keyed by the LOS bin of the stay the visit leads to; codes come from <c>items.homeMedication</c>.</summary>
    public VolumeGroup? EdMedicationStatement { get; init; }

    /// <summary>Standalone ICU medication administrations per ICU stay, keyed by the ICU segment's LOS bin; from the formulary.</summary>
    public VolumeGroup? IcuMedication { get; init; }

    /// <summary>
    /// Microbiology specimens per hospital stay, keyed by the stay's LOS bin; each is cultured once by a test of
    /// <c>items.microTest</c>, whose organisms and susceptibilities follow by <c>chains</c>, so the density thins whole cultures.
    /// </summary>
    public VolumeGroup? Microbiology { get; init; }

    /// <summary>ICU output rounds per ICU stay, keyed by the ICU segment's LOS bin; each round charts every <c>items.output</c> entry once.</summary>
    public VolumeGroup? Output { get; init; }

    /// <summary>ICU datetime events (such as a line insertion time) per ICU stay, keyed by the ICU segment's LOS bin; codes come from <c>items.datetimeEvent</c>.</summary>
    public VolumeGroup? DatetimeEvent { get; init; }

    /// <summary>ED triage assessments per ED visit, keyed by the LOS bin of the stay the visit leads to; each charts every <c>items.edTriage</c> entry once.</summary>
    public VolumeGroup? EdTriage { get; init; }

    /// <summary>ED vital-sign rounds per ED visit, keyed by the LOS bin of the stay the visit leads to; each charts every <c>items.edVitalSigns</c> entry once.</summary>
    public VolumeGroup? EdVitalSigns { get; init; }

    /// <summary>Every volume group with its JSON name, in document order, so validation never skips one.</summary>
    internal IReadOnlyList<(string Name, VolumeGroup? Group)> Groups() =>
    [
        ("lab", Lab),
        ("chart", Chart),
        ("diagnosis", Diagnosis),
        ("edDiagnosis", EdDiagnosis),
        ("procedure", Procedure),
        ("edProcedure", EdProcedure),
        ("procedureEvent", ProcedureEvent),
        ("medication", Medication),
        ("edMedication", EdMedication),
        ("edMedicationStatement", EdMedicationStatement),
        ("icuMedication", IcuMedication),
        ("microbiology", Microbiology),
        ("output", Output),
        ("datetimeEvent", DatetimeEvent),
        ("edTriage", EdTriage),
        ("edVitalSigns", EdVitalSigns),
    ];
}
