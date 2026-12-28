// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Learns <c>topology</c> from the stay census, hospital encounters and Patient resources: <c>staysPerPatient</c>
/// (hospital stays of each patient with at least one), <c>losDays</c> (stays with a timed hospital period),
/// <c>edShare</c> and <c>icuShare</c> (stays with a linked ED visit or ICU stay), <c>icuLosDays</c> (timed linked ICU
/// stays), <c>admitSource</c> and <c>dischargeDisposition</c>, <c>losBins</c> (always <see cref="StayCensus.LosBins"/>)
/// and <c>patientsPerFacility</c>. Not thread-safe.
/// </summary>
/// <remarks>
/// <para>A facility is the Organization an admitted patient's <c>managingOrganization</c> names; each facility is a
/// cell. The engine fills facilities with consecutive patients, so every facility but the last holds exactly
/// <c>patientsPerFacility</c>: the largest admitted facility is learned, but only when at least two are admitted,
/// because a corpus within one facility shows only a lower bound. <c>support.topology.facilities</c> counts the
/// admitted facilities.</para>
/// <para>Admit sources and dispositions come from the first coding of the HL7 code system in
/// <c>hospitalization.admitSource</c> and <c>hospitalization.dischargeDisposition</c>, as the engine writes them, and
/// are learned as stay frequencies over the codes a model may weight: admit sources of stays without a linked ED visit
/// other than <c>emd</c>, dispositions other than <c>exp</c> (the engine assigns both itself). Every weighted code is
/// written, unobserved or suppressed ones as 0. A value with no such coding counts in
/// <c>support.topology.unrecognizedCodes</c>.</para>
/// <para>Memory: per distinct Patient naming a facility, two 64-bit hashes (about 28 bytes with dictionary overhead);
/// per coded hospital encounter, a hash and two code indices (about 28 bytes). Repeats merge order-independently:
/// the least facility hash, the least code index.</para>
/// <para>The engine ends an ICU stay with its hospital stay, so an ICU stay filling its hospital stay may have been drawn
/// longer: <c>icuLosDays</c> is estimated with those as cut (<see cref="CutValues"/>), or, when <c>asObserved</c>, as a
/// verifier compares it with the engine's cut stays, is the table of the lengths recorded.</para>
/// <para>Units are not learned. <c>support.topology</c> also adds <c>unlinkedEncounters</c> and <c>untimedStays</c> from
/// the census and a <c>note</c>.</para>
/// </remarks>
internal sealed class TopologyAnalyzer(StayCensus census, bool asObserved = false) : IModelSectionAnalyzer
{
    private const int DayDecimals = 3;
    private const int CountDecimals = 2;
    private const string OrganizationType = "Organization";
    private const ulong FacilitySeed = 0x6661_6369_6C69_7479; // "facility"
    private const byte NoCode = byte.MaxValue;

    private const string Note =
        "icuLosDays is estimated as before the end of the hospital stay cut any ICU stay, as the engine cuts what it draws from "
        + "it. losBins are fixed at the default model's edges (short below 2 days, medium below 7, long), not learned.";

    // Every code of each system, ordinal-sorted; a stay's code is stored as its index.
    private static readonly string[] AdmitSources =
        [.. EncounterTerminology.WeightedAdmitSources.Append(EncounterTerminology.EmergencyAdmitSource).Order(StringComparer.Ordinal)];

    private static readonly string[] DischargeDispositions =
        [.. EncounterTerminology.WeightedDischargeDispositions.Append(EncounterTerminology.ExpiredDisposition).Order(StringComparer.Ordinal)];

    private readonly SectionSupport _support = new();
    private readonly Dictionary<ulong, ulong> _facilities = [];
    private readonly Dictionary<ulong, (byte AdmitSource, byte Disposition)> _hospitalizations = [];
    private long _unrecognizedCodes;

    public string Section => "topology";

    public void Observe(ResourceKind kind, JsonElement resource)
    {
        switch (kind)
        {
            case ResourceKind.HospitalEncounter:
                ObserveHospitalization(resource);
                _support.Count(resource);
                break;
            case ResourceKind.EdEncounter or ResourceKind.IcuEncounter:
                _support.Count(resource);
                break;
            case ResourceKind.Patient:
                _support.Count(resource);
                if (PatientKeys.TryGet(resource, out ulong patient)
                    && FhirReference.IdOf(resource, "managingOrganization", OrganizationType) is { Length: > 0 } id)
                {
                    ulong facility = StableHash.Hash64(id, FacilitySeed);
                    _facilities[patient] = _facilities.TryGetValue(patient, out ulong existing) ? Math.Min(existing, facility) : facility;
                }

                break;
        }
    }

    public void Complete(JsonObject modelOut, LearnOptions options)
    {
        var cells = new SectionCells(options);
        QuantileSketch staysPerPatient = cells.NewSketch();
        QuantileSketch losDays = cells.NewSketch();
        var icuLosDays = new CutValues();
        var admitSources = new CategoryTally();
        var dispositions = new CategoryTally();
        var facilityPatients = new Dictionary<ulong, int>();
        int losPatients = 0;
        long stays = 0;
        long edStays = 0;
        long icuStays = 0;
        var ed = new ShareCounts();
        var icu = new ShareCounts();
        foreach (ReadOnlyMemory<CensusStay> patientStays in census.Patients)
        {
            bool timed = false;
            var patientEd = new ShareCounts();
            var patientIcu = new ShareCounts();
            foreach (CensusStay stay in patientStays.Span)
            {
                if (stay.HospitalTimed)
                {
                    losDays.Add(stay.LosDays, stay.Patient);
                    timed = true;
                }

                edStays += stay.HasEd ? 1 : 0;
                icuStays += stay.HasIcu ? 1 : 0;
                patientEd = patientEd.With(stay.HasEd);
                patientIcu = patientIcu.With(stay.HasIcu);
                TallyHospitalization(stay, admitSources, dispositions);
            }

            ulong patient = patientStays.Span[0].Patient;
            if (_facilities.TryGetValue(patient, out ulong facility))
            {
                facilityPatients[facility] = facilityPatients.GetValueOrDefault(facility) + 1;
            }

            admitSources.EndPatient();
            dispositions.EndPatient();
            stays += patientStays.Length;
            staysPerPatient.Add(patientStays.Length, patient);
            losPatients += timed ? 1 : 0;
            ed = ed.Add(patientEd);
            icu = icu.Add(patientIcu);
        }

        foreach ((ulong patient, double days, bool fillsStay) in census.IcuStays)
        {
            icuLosDays.Add(days, isCut: fillsStay && !asObserved, patient);
        }

        (QuantileSketch icuDays, int icuPatients) = icuLosDays.Uncut(cells);
        int patients = census.Patients.Count;
        var cellSupport = new CellSupport();
        Record(cells.Quantiles("staysPerPatient", staysPerPatient, patients, CountDecimals, least: 1), "staysPerPatient", patients, staysPerPatient.Count);
        Record(cells.Quantiles("losDays", losDays, losPatients, DayDecimals), "losDays", losPatients, losDays.Count);
        Record(cells.Share("edShare", edStays, stays, patients, ed.WithHit, ed.WithMiss), "edShare", patients, stays);
        Record(cells.Share("icuShare", icuStays, stays, patients, icu.WithHit, icu.WithMiss), "icuShare", patients, stays);
        Record(cells.Quantiles("icuLosDays", icuDays, icuPatients, DayDecimals), "icuLosDays", icuPatients, icuLosDays.Count);
        long admitted = cells.Categorical("admitSource", EncounterTerminology.WeightedAdmitSources, admitSources);
        Record(admitted > 0, "admitSource", admitSources.Patients, admitted);
        long discharged = cells.Categorical("dischargeDisposition", EncounterTerminology.WeightedDischargeDispositions, dispositions);
        Record(discharged > 0, "dischargeDisposition", dispositions.Patients, discharged);
        (int facilities, int largest) = AdmittedFacilities(cells, facilityPatients);
        if (facilities >= 2)
        {
            cells.Section["patientsPerFacility"] = largest;
        }

        if (cells.Section.Count > 0 || stays > 0)
        {
            cells.Section["losBins"] = LosBinsJson();
            modelOut[Section] = cells.Section;
        }

        _support.Write(modelOut, Section, cells.SuppressedCells);
        cellSupport.Write(modelOut, Section);
        JsonNode support = modelOut[SectionSupport.SupportProperty]![Section]!;
        support["facilities"] = facilities;
        support["unlinkedEncounters"] = census.UnlinkedEncounters;
        support["untimedStays"] = census.UntimedStays;
        support["unrecognizedCodes"] = _unrecognizedCodes;
        support["note"] = Note;

        void Record(bool written, string property, long cellPatients, long records)
        {
            if (written)
            {
                cellSupport.Add(CellSupport.PathOf(Section, property), cellPatients, records);
            }
        }
    }

    private static JsonObject LosBinsJson()
    {
        var bins = new JsonObject();
        foreach ((string name, LosBin bin) in StayCensus.LosBins)
        {
            bins[name] = new JsonObject { ["upperDays"] = bin.UpperDays };
        }

        return bins;
    }

    // The facilities resting on enough admitted patients and the largest of them; every thinner one is a suppressed cell.
    private static (int Facilities, int Largest) AdmittedFacilities(SectionCells cells, Dictionary<ulong, int> facilityPatients)
    {
        int facilities = 0;
        int largest = 0;
        foreach (int patients in facilityPatients.Values)
        {
            if (cells.Admit(patients))
            {
                facilities++;
                largest = Math.Max(largest, patients);
            }
        }

        return (facilities, largest);
    }

    private void TallyHospitalization(CensusStay stay, CategoryTally admitSources, CategoryTally dispositions)
    {
        if (!_hospitalizations.TryGetValue(stay.Encounter, out (byte AdmitSource, byte Disposition) codes))
        {
            return;
        }

        if (codes.AdmitSource != NoCode && !stay.HasEd && AdmitSources[codes.AdmitSource] != EncounterTerminology.EmergencyAdmitSource)
        {
            admitSources.Observe(AdmitSources[codes.AdmitSource]);
        }

        if (codes.Disposition != NoCode && DischargeDispositions[codes.Disposition] != EncounterTerminology.ExpiredDisposition)
        {
            dispositions.Observe(DischargeDispositions[codes.Disposition]);
        }
    }

    private void ObserveHospitalization(JsonElement resource)
    {
        if (!resource.TryGetProperty("hospitalization", out JsonElement hospitalization) || hospitalization.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        byte admitSource = CodeOf(hospitalization, "admitSource", EncounterTerminology.AdmitSourceSystem, AdmitSources);
        byte disposition = CodeOf(hospitalization, "dischargeDisposition", EncounterTerminology.DischargeDispositionSystem, DischargeDispositions);
        if ((admitSource, disposition) == (NoCode, NoCode)
            || FhirReference.StringProperty(resource, "id") is not { Length: > 0 } id)
        {
            return;
        }

        ulong key = StayCensus.EncounterKey(id);
        _hospitalizations[key] = _hospitalizations.TryGetValue(key, out (byte AdmitSource, byte Disposition) existing)
            ? (Math.Min(existing.AdmitSource, admitSource), Math.Min(existing.Disposition, disposition))
            : (admitSource, disposition);
    }

    // The index of the first coding of system that names a code of the system; NoCode when the concept is absent, and
    // NoCode counted as unrecognized when present without such a coding.
    private byte CodeOf(JsonElement hospitalization, string property, string system, string[] codes)
    {
        if (!hospitalization.TryGetProperty(property, out JsonElement concept))
        {
            return NoCode;
        }

        if (concept.ValueKind == JsonValueKind.Object
            && concept.TryGetProperty("coding", out JsonElement codings)
            && codings.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement coding in codings.EnumerateArray())
            {
                if (coding.ValueKind != JsonValueKind.Object
                    || !coding.TryGetProperty("system", out JsonElement codingSystem) || codingSystem.ValueKind != JsonValueKind.String
                    || !codingSystem.ValueEquals(system)
                    || !coding.TryGetProperty("code", out JsonElement code) || code.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                for (int i = 0; i < codes.Length; i++)
                {
                    if (code.ValueEquals(codes[i]))
                    {
                        return (byte)i;
                    }
                }
            }
        }

        _unrecognizedCodes++;
        return NoCode;
    }

    // Patients with at least one stay that has (WithHit) or lacks (WithMiss) a linked encounter; per patient, 0 or 1 each.
    private readonly record struct ShareCounts(int WithHit, int WithMiss)
    {
        public ShareCounts With(bool hit) => hit ? this with { WithHit = 1 } : this with { WithMiss = 1 };

        public ShareCounts Add(ShareCounts patient) => new(WithHit + patient.WithHit, WithMiss + patient.WithMiss);
    }
}
