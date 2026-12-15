// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// Emits each stay's encounters from the skeleton: the ED visit (class <c>EMER</c>) when the stay arrives
/// through the ED, the hospital stay (<c>IMP</c>), and the ICU stay (<c>ACUTE</c>) when it has one. The ED visit and
/// the ICU stay are <c>partOf</c> the hospital stay; every encounter's <c>serviceProvider</c> is the patient's facility
/// Organization and its location history names units of that facility (<c>topology.units</c>). All three share the
/// encounter identifier system, a <c>usual</c> identifier the facility assigns, and differ by profile.
/// </summary>
/// <remarks>
/// <para>
/// Locations: the ED visit is in an ED unit and the ICU stay in an ICU unit for their whole period; the hospital stay is
/// in a ward unit, then the stay's ICU unit for the ICU period, then the ward again. Zero-length segments are dropped and
/// adjacent segments in one Location merged, so before any quirk the periods are contiguous and span the encounter (a
/// zero-length stay keeps one zero-length ward segment). A stay picks one unit per role, uniformly among that role's units
/// in key order; a role without units is the facility's building.
/// </para>
/// <para>
/// Systematic quirks (<see cref="QuirksSection"/>), the flavor's temporal shape rather than faults: with
/// <c>edEndsBeforeAdmission</c>, an ED visit usually ends before admission (<see cref="EdEnd"/>); its location ends with it
/// and the other providers keep the visit's events within it. With <c>lastLocationOverrun</c>, a hospital stay's last
/// location ends a drawn overrun after the stay (authored: median 12 minutes, up to 4 h); ED and ICU locations end with their
/// encounter. Both only move instants, drawing from their own scopes, so they add no resource and shift no existing draw.
/// </para>
/// <para>
/// Hospitalization: with <c>topology.admitSource</c> set, a stay arriving through the ED gets <c>emd</c> and any other
/// stay draws from the weights, and the ED visit itself records where the patient came from, drawn from authored weights
/// (<see cref="EdAdmitSources"/>); with <c>topology.dischargeDisposition</c> set, the last stay of a patient who dies
/// (<see cref="PatientSkeleton.DeceasedEpoch"/>) gets <c>exp</c> and any other stay draws from the weights. Either absent
/// omits that code. An ED visit has no discharge disposition: every visit leads to the hospital stay it is part of, and
/// the HL7 discharge-disposition code system has no code for an admission to the same hospital.
/// </para>
/// <para>
/// Standard codings, authored (<c>default-model.sources.md</c>, "Patient and encounter shapes"): every encounter's class
/// carries its v3-ActCode display and its type a SNOMED CT procedure (ED visit, ICU admission, and an
/// emergency, elective or other hospital admission). A hospital stay arriving through the ED has priority <c>EM</c>;
/// any other draws elective (<c>EL</c>, typed elective admission) at <see cref="ElectiveShare"/>, else urgent
/// (<c>UR</c>). Every hospital stay draws its HL7 v2 hospital service (<c>serviceType</c>) from authored weights.
/// </para>
/// <para>
/// Encounter ids use local key <c>stay:{ordinal}</c> and identifiers the tuple (ordinal); the kind is part of both, so the three
/// encounters of one stay get distinct ones. Other providers reference them through <see cref="HospitalEncounterId"/>,
/// <see cref="EdEncounterId"/> and <see cref="IcuEncounterId"/>. Draws: every scope at slot = stay ordinal; the coding
/// draws use scopes of their own, so they shift none of the earlier ones.
/// </para>
/// </remarks>
internal sealed class EncountersProvider : ICohortProvider
{
    private const ulong WardUnitScope = 1;
    private const ulong IcuUnitScope = 2;
    private const ulong EdUnitScope = 3;
    private const ulong AdmitSourceScope = 4;
    private const ulong DischargeDispositionScope = 5;
    private const ulong EdLeadScope = 6;
    private const ulong HospitalOverrunScope = 7;
    private const ulong PriorityScope = 8;
    private const ulong ServiceTypeScope = 9;
    private const ulong EdAdmitSourceScope = 10;

    // Authored (illustrative): the share of admissions not arriving through the ED that are planned.
    private const double ElectiveShare = 0.6;

    // The share is a rounded headline aggregate of the reference corpus; the lead range and the overrun's magnitude are
    // authored (default-model.sources.md, `quirks`).
    private const double EdEndsBeforeAdmissionShare = 0.99;
    private const long MinEdLeadSeconds = 1;
    private const long MaxEdLeadSeconds = 60 * 60;

    // Hours by which a hospital stay's last location outlasts the stay, authored (illustrative) as a documentation lag:
    // the transfer is recorded minutes after discharge (median 12 minutes), occasionally a few hours later (up to 4 h).
    private static readonly IDistribution OverrunHours = DistributionFactory.Create(
        new DistributionSpec(DistributionFactory.QuantilesFamily, Value: null, Knots: [0.02, 0.05, 0.1, 0.15, 0.2, 0.3, 0.5, 1, 4], Weights: null, Components: null),
        "$.quirks.lastLocationOverrun");

    // SNOMED CT procedures with their preferred terms: the ED visit is a |Patient encounter procedure| (308335008), the
    // admissions are |Admission procedure|s (305056002).
    private static readonly CodedValue EdVisitType = new("4525004", "Emergency department patient visit");
    private static readonly CodedValue IcuAdmissionType = new("305351004", "Admission to intensive care unit");
    private static readonly CodedValue EmergencyAdmissionType = new("183452005", "Emergency hospital admission");
    private static readonly CodedValue ElectiveAdmissionType = new("8715000", "Hospital admission, elective");
    private static readonly CodedValue AdmissionType = new("32485007", "Hospital admission");

    // HL7 v3 ActPriority codes with their displays.
    private static readonly CodedValue EmergencyPriority = new("EM", "emergency");
    private static readonly CodedValue ElectivePriority = new("EL", "elective");
    private static readonly CodedValue UrgentPriority = new("UR", "urgent");

    // HL7 v2 table 0069 hospital services (the suggested values); weights authored (illustrative), medicine dominating.
    private static readonly WeightedCodes HospitalServices = new(
        "hospital service",
        [
            ("MED", "Medical Service", 0.6),
            ("SUR", "Surgical Service", 0.25),
            ("CAR", "Cardiac Service", 0.1),
            ("PUL", "Pulmonary Service", 0.04),
            ("URO", "Urology Service", 0.01),
        ]);

    // Where an ED patient came from, in the HL7 admit-source codes; weights authored (illustrative). Most patients present
    // themselves or arrive by ambulance from home, which the code system has no code for, so "other" dominates.
    private static readonly WeightedCodes EdAdmitSources = new(
        "ED admit source",
        [EdArrival("other", 0.7), EdArrival("gp", 0.1), EdArrival("nursing", 0.08), EdArrival("hosp-trans", 0.07), EdArrival("mp", 0.05)]);

    private readonly EncounterEmitter _emitter;
    private readonly CohortShapes _shapes;
    private readonly int _patientsPerFacility;
    private readonly string[] _wardUnits;
    private readonly string[] _icuUnits;
    private readonly string[] _edUnits;
    private readonly ICategoricalDistribution? _admitSources;
    private readonly ICategoricalDistribution? _dischargeDispositions;
    private readonly Dictionary<string, CodedValue> _admitSourceCodings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CodedValue> _dischargeDispositionCodings = new(StringComparer.Ordinal);
    private readonly bool _edEndsBeforeAdmission;
    private readonly bool _lastLocationOverrun;

    public EncountersProvider(EncounterEmitter emitter, CohortShapes shapes, CohortModel model)
    {
        _emitter = emitter;
        _shapes = shapes;
        _edEndsBeforeAdmission = model.Quirks.AppliesEdEndsBeforeAdmission;
        _lastLocationOverrun = model.Quirks.AppliesLastLocationOverrun;
        TopologySection topology = model.Topology;
        _patientsPerFacility = topology.PatientsPerFacility;
        _wardUnits = UnitsOf(topology, "ward");
        _icuUnits = UnitsOf(topology, "icu");
        _edUnits = UnitsOf(topology, "ed");

        // The validated model names only codes of the two code systems, so every display resolves.
        if (topology.AdmitSource is { } admitSource)
        {
            _admitSources = DistributionFactory.CreateCategorical(admitSource, "$.topology.admitSource");
            foreach (string code in admitSource.Weights!.Keys.Append(EncounterTerminology.EmergencyAdmitSource))
            {
                _admitSourceCodings[code] = new CodedValue(code, EncounterTerminology.AdmitSourceDisplay(code)!);
            }
        }

        if (topology.DischargeDisposition is { } dischargeDisposition)
        {
            _dischargeDispositions = DistributionFactory.CreateCategorical(dischargeDisposition, "$.topology.dischargeDisposition");
            foreach (string code in dischargeDisposition.Weights!.Keys.Append(EncounterTerminology.ExpiredDisposition))
            {
                _dischargeDispositionCodings[code] = new CodedValue(code, EncounterTerminology.DischargeDispositionDisplay(code)!);
            }
        }
    }

    public int ProviderId => ProviderIds.Encounters;

    public string Name => "encounters";

    public static string StayKey(int ordinal) => string.Create(CultureInfo.InvariantCulture, $"stay:{ordinal}");

    public static string HospitalEncounterId(PatientContext patient, int ordinal) => patient.Id(ResourceKind.HospitalEncounter, StayKey(ordinal));

    public static string EdEncounterId(PatientContext patient, int ordinal) => patient.Id(ResourceKind.EdEncounter, StayKey(ordinal));

    public static string IcuEncounterId(PatientContext patient, int ordinal) => patient.Id(ResourceKind.IcuEncounter, StayKey(ordinal));

    /// <summary>The identifier value of the encounter of <paramref name="kind"/> of stay <paramref name="ordinal"/>.</summary>
    public static string EncounterIdentifier(PatientContext patient, ResourceKind kind, int ordinal) => patient.Identifier(kind, [ordinal]);

    /// <summary>
    /// When the ED visit of stay <paramref name="ordinal"/> ends as written: at admission (<paramref name="edDepart"/>), or,
    /// with the <c>edEndsBeforeAdmission</c> quirk on, in 99% of visits a drawn lead of up to an hour before it, always
    /// leaving the visit at least one second long (a visit of a second or less ends at admission). Providers writing the
    /// visit's events bound them by it so they stay within the visit; the draw is stateless, so reading it consumes nothing.
    /// </summary>
    public static long EdEnd(PatientContext patient, int ordinal, long edArrival, long edDepart, bool edEndsBeforeAdmission)
    {
        if (!edEndsBeforeAdmission)
        {
            return edDepart;
        }

        // One draw both decides and sizes the lead: below the share, u / share is itself uniform on [0, 1). The lead is
        // bounded by the visit's length less a second, so the visit never collapses onto its arrival.
        long maxLead = Math.Min(MaxEdLeadSeconds, edDepart - edArrival - 1);
        double u = patient.Uniform(ProviderIds.Encounters, EdLeadScope, (ulong)ordinal);
        return u < EdEndsBeforeAdmissionShare && maxLead >= MinEdLeadSeconds
            ? edDepart - StayVolume.Within(MinEdLeadSeconds, maxLead, u / EdEndsBeforeAdmissionShare)
            : edDepart;
    }

    public void Generate(PatientContext patient, IResourceWriter writer)
    {
        long facility = FacilityMath.Of(patient.PatientIndex, _patientsPerFacility);
        string organizationId = ReferenceProvider.OrganizationId(patient.Seed, facility);
        IReadOnlyList<StaySkeleton> stays = patient.Skeleton.Stays;
        foreach (StaySkeleton stay in stays)
        {
            ulong slot = (ulong)stay.Ordinal;
            string hospitalId = HospitalEncounterId(patient, stay.Ordinal);
            string ward = UnitLocation(patient, facility, _wardUnits, WardUnitScope, slot);

            if (stay.EdArrivalEpoch is { } edArrival && stay.EdDepartEpoch is { } edDepart)
            {
                string ed = UnitLocation(patient, facility, _edUnits, EdUnitScope, slot);
                long edEnd = EdEnd(patient, stay.Ordinal, edArrival, edDepart, _edEndsBeforeAdmission);
                CodedValue? edAdmitSource = _admitSources is null ? null : EdAdmitSources.Pick(patient.Uniform(ProviderId, EdAdmitSourceScope, slot));
                Write(
                    patient, writer, ResourceKind.EdEncounter, stay.Ordinal, "EMER", _shapes.EdEncounterProfile, edArrival, edEnd,
                    EdVisitType, serviceType: null, priority: null, edAdmitSource, dischargeDisposition: null,
                    [new EncounterLocation(ed, edArrival, edEnd)], organizationId, hospitalId);
            }

            string? icu = stay.IcuStartEpoch is null ? null : UnitLocation(patient, facility, _icuUnits, IcuUnitScope, slot);
            bool expires = patient.Skeleton.DeceasedEpoch is not null && stay.Ordinal == stays.Count - 1;
            (CodedValue type, CodedValue priority) = Admission(patient, stay, slot);
            Write(
                patient,
                writer,
                ResourceKind.HospitalEncounter,
                stay.Ordinal,
                "IMP",
                _shapes.HospitalEncounterProfile,
                stay.AdmitEpoch,
                stay.DischargeEpoch,
                type,
                HospitalServices.Pick(patient.Uniform(ProviderId, ServiceTypeScope, slot)),
                priority,
                AdmitSource(patient, stay, slot),
                DischargeDisposition(patient, expires, slot),
                HospitalLocations(patient, stay, ward, icu),
                organizationId,
                partOfId: null);

            if (stay.IcuStartEpoch is { } icuStart && stay.IcuEndEpoch is { } icuEnd)
            {
                Write(
                    patient, writer, ResourceKind.IcuEncounter, stay.Ordinal, "ACUTE", _shapes.IcuEncounterProfile, icuStart, icuEnd,
                    IcuAdmissionType, serviceType: null, priority: null, admitSource: null, dischargeDisposition: null,
                    [new EncounterLocation(icu!, icuStart, icuEnd)], organizationId, hospitalId);
            }
        }
    }

    private static (string Code, string Display, double Weight) EdArrival(string code, double weight) =>
        (code, EncounterTerminology.AdmitSourceDisplay(code)!, weight);

    private static string[] UnitsOf(TopologySection topology, string role) =>
        [.. topology.Units.Where(unit => string.Equals(unit.Value.Role, role, StringComparison.Ordinal)).Select(unit => unit.Key).Order(StringComparer.Ordinal)];

    // Ward, ICU, ward; a segment of zero length is dropped and one in the same Location as the previous extends it. With the
    // lastLocationOverrun quirk the last segment then outlasts the stay by a drawn overrun.
    private List<EncounterLocation> HospitalLocations(PatientContext patient, StaySkeleton stay, string ward, string? icu)
    {
        List<EncounterLocation> segments = new(3);
        if (icu is not null && stay.IcuStartEpoch is { } icuStart && stay.IcuEndEpoch is { } icuEnd)
        {
            Add(ward, stay.AdmitEpoch, icuStart);
            Add(icu, icuStart, icuEnd);
            Add(ward, icuEnd, stay.DischargeEpoch);
        }
        else
        {
            Add(ward, stay.AdmitEpoch, stay.DischargeEpoch);
        }

        if (segments.Count == 0)
        {
            segments.Add(new EncounterLocation(ward, stay.AdmitEpoch, stay.DischargeEpoch));
        }

        if (_lastLocationOverrun)
        {
            double hours = OverrunHours.Sample(patient.Uniform(ProviderId, HospitalOverrunScope, (ulong)stay.Ordinal));
            long overrun = Math.Max(1, (long)Math.Round(hours * 3600, MidpointRounding.AwayFromZero));
            segments[^1] = segments[^1] with { PeriodEnd = stay.DischargeEpoch + overrun };
        }

        return segments;

        void Add(string location, long start, long end)
        {
            if (end <= start)
            {
                return;
            }

            if (segments.Count > 0 && string.Equals(segments[^1].LocationId, location, StringComparison.Ordinal))
            {
                segments[^1] = segments[^1] with { PeriodEnd = end };
            }
            else
            {
                segments.Add(new EncounterLocation(location, start, end));
            }
        }
    }

    private string UnitLocation(PatientContext patient, long facility, string[] units, ulong scope, ulong slot) => units.Length == 0
        ? ReferenceProvider.SiteLocationId(patient.Seed, facility)
        : ReferenceProvider.LocationId(patient.Seed, facility, units[Math.Min((int)(patient.Uniform(ProviderId, scope, slot) * units.Length), units.Length - 1)]);

    // An ED arrival is an emergency admission; any other is elective at its share, else urgent.
    private (CodedValue Type, CodedValue Priority) Admission(PatientContext patient, StaySkeleton stay, ulong slot)
    {
        if (stay.EdArrivalEpoch is not null)
        {
            return (EmergencyAdmissionType, EmergencyPriority);
        }

        return patient.Uniform(ProviderId, PriorityScope, slot) < ElectiveShare
            ? (ElectiveAdmissionType, ElectivePriority)
            : (AdmissionType, UrgentPriority);
    }

    private CodedValue? AdmitSource(PatientContext patient, StaySkeleton stay, ulong slot)
    {
        if (_admitSources is null)
        {
            return null;
        }

        string code = stay.EdArrivalEpoch is not null
            ? EncounterTerminology.EmergencyAdmitSource
            : _admitSources.Pick(patient.Uniform(ProviderId, AdmitSourceScope, slot));
        return _admitSourceCodings[code];
    }

    private CodedValue? DischargeDisposition(PatientContext patient, bool expires, ulong slot)
    {
        if (_dischargeDispositions is null)
        {
            return null;
        }

        string code = expires
            ? EncounterTerminology.ExpiredDisposition
            : _dischargeDispositions.Pick(patient.Uniform(ProviderId, DischargeDispositionScope, slot));
        return _dischargeDispositionCodings[code];
    }

    private void Write(
        PatientContext patient,
        IResourceWriter writer,
        ResourceKind kind,
        int ordinal,
        string classCode,
        string profile,
        long start,
        long end,
        CodedValue type,
        CodedValue? serviceType,
        CodedValue? priority,
        CodedValue? admitSource,
        CodedValue? dischargeDisposition,
        IReadOnlyList<EncounterLocation> locations,
        string organizationId,
        string? partOfId)
    {
        string key = StayKey(ordinal);
        string id = patient.Id(kind, key);
        ResourceFaults faults = patient.Faults(kind, key, id);
        var values = new EncounterValues(
            Id: id,
            IdentifierValue: EncounterIdentifier(patient, kind, ordinal),
            IdentifierAssignerId: organizationId,
            ClassCode: classCode,
            Profile: profile,
            PatientId: patient.PatientId,
            PeriodStart: start,
            PeriodEnd: end,
            Type: type,
            ServiceType: serviceType,
            Priority: priority,
            AdmitSource: admitSource,
            DischargeDisposition: GraphFaults.Optional(in faults, dischargeDisposition),
            Locations: locations,
            ServiceProviderId: organizationId,
            PartOfId: partOfId);
        _emitter.Write(in values, patient.Output);
        patient.Commit(kind, writer);
    }
}
