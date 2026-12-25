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
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// Emits each stay's medications: hospital orders (<c>volumes.medication</c>) with the pharmacy dispenses
/// (<c>chains.requestToDispense</c>) and ward administrations (<c>chains.requestToAdministration</c>) that follow them;
/// standalone ED dispenses (<c>volumes.edMedication</c>) and ED home-medication statements
/// (<c>volumes.edMedicationStatement</c>, coded from <c>items.homeMedication</c>); and standalone ICU administrations
/// (<c>volumes.icuMedication</c>). Orders, ED dispenses and ICU administrations pick from the formulary
/// (<c>items.drug</c> and <c>items.compound</c>) by weight; an order's dispenses and administrations give its pick. An
/// absent volume group or chain emits nothing.
/// </summary>
/// <remarks>
/// <para>
/// Counts: hospital and ED kinds by the hospital stay's LOS bin (an ED visit is binned by the stay it leads to); ICU
/// administrations by the ICU segment's LOS bin, like charting. A request has dispenses with probability
/// <c>requestToDispense.share</c> and then <c>children</c> of them (at least 1), and likewise administrations, whose
/// <c>children</c> are the doses planned: those due after the discharge are not given (<see cref="DoseSchedule"/>). Each
/// chain has its own draws, so the two are independent and changing one leaves the other and the orders unchanged.
/// </para>
/// <para>
/// Times: an order is authored at a uniform instant in the stay; its dispenses are handed over at uniform instants between
/// the order and the discharge and its administrations given on the order's frequency from the order on
/// (<see cref="DoseSchedule"/>), with the order's medication and the hospital encounter as context. ED dispenses fall within the ED visit; a visit's statements share one reconciliation instant
/// within it and never repeat a code. An ICU administration is given at a uniform instant in the ICU stay or, for an
/// infusion, over the time its dose takes at its rate, within the ICU stay (<see cref="Infusion"/>).
/// </para>
/// <para>
/// Shapes: an order references the pick's Medication in the patient's facility catalog, except a share
/// (<see cref="RequestCodedShare"/>) that codes it inline and carries nothing else; a catalog order carries the pick's
/// dosage instruction (text, route, the infusion duration of an infused pick, and at their shares the frequency code, the
/// dose and the maximum dose per day) and, at its share, a dispense request valid from the order to the discharge. Every
/// other kind codes its medication inline. A hospital dispense carries the dosage instruction's frequency code, route and infusion
/// duration, and at its share the maximum dose; a ward administration, at its share, the dosage's text, method and dose;
/// an ICU administration, categorised inpatient, its method and dose, and is an infusion over a period at the pick's rate
/// when the pick has one, else a single dose at an instant. A pick without dosing writes no dosage. Every share is
/// authored from a stated FHIR R4 or pharmacy-practice rationale (<c>default-model.sources.md</c>, medication shapes);
/// an order's are shares of all orders, so a catalog order draws each at its share over the catalog orders' share.
/// </para>
/// <para>
/// ED dispenses and ICU administrations reference no order: in R4 both links are optional, and linking them would tie
/// their medication and timing to a hospital order, either coupling ED and ICU volumes to the order chains or adding
/// orders that would skew the chain shares. The ED visit precedes admission, so no hospital order exists to fill.
/// </para>
/// <para>
/// Draws: count scopes at slot = stay ordinal; per-event scopes at <see cref="PatientContext.Slot"/>(stay, n). A
/// child's time draw uses scope <c>tag | (k &lt;&lt; 8)</c> for child <c>k</c> of request slot (stay, n): every fixed
/// scope is below 256, so no (scope, slot) pair is used twice. Event <c>n</c> and child <c>k</c> keep their draws
/// whatever the counts, so lowering a density drops trailing events without changing the rest. Ids and identifiers:
/// <c>stay:{o}:rx:{n}</c>, <c>stay:{o}:rx:{n}:disp:{k}</c>, <c>stay:{o}:rx:{n}:admin:{k}</c>, <c>stay:{o}:ed-rx:{n}</c>,
/// <c>stay:{o}:ed-stmt:{n}</c>, <c>stay:{o}:icu-admin:{n}</c>.
/// </para>
/// </remarks>
internal sealed class MedicationsProvider : ICohortProvider
{
    private const ulong RequestCountScope = 1;
    private const ulong RequestMedicationScope = 2;
    private const ulong RequestAuthoredScope = 3;
    private const ulong DispenseChainScope = 4;
    private const ulong DispenseCountScope = 5;
    private const ulong DispenseTimeTag = 6;
    private const ulong AdministrationChainScope = 7;
    private const ulong AdministrationCountScope = 8;
    private const ulong AdministrationTimeTag = 9;
    private const ulong EdDispenseCountScope = 10;
    private const ulong EdDispenseMedicationScope = 11;
    private const ulong EdDispenseTimeScope = 12;
    private const ulong EdStatementCountScope = 13;
    private const ulong EdStatementCodeScope = 14;
    private const ulong EdStatementTimeScope = 15;
    private const ulong IcuAdministrationCountScope = 16;
    private const ulong IcuAdministrationMedicationScope = 17;
    private const ulong IcuAdministrationStartScope = 18;
    private const ulong RequestFormScope = 20;
    private const ulong RequestValidityScope = 21;
    private const ulong RequestDoseScope = 22;
    private const ulong RequestTimingCodeScope = 23;
    private const ulong RequestMaxDoseScope = 24;
    private const ulong DispenseMaxDoseTag = 25;
    private const ulong AdministrationDosageTag = 26;

    private const int ChildIndexShift = 8;

    // Authored from the FHIR R4 and pharmacy-practice rationale in default-model.sources.md (medication shapes): the
    // shares of all orders coded inline (non-formulary orders), with a dispense request (all but one-time and stat
    // orders), a structured dose (all but protocol, sliding-scale and titration orders) and a frequency code (standard
    // scheduled frequencies only); and of ward administrations with a dosage (the eMAR records the dose given).
    private const double RequestCodedShare = 0.05;
    private const double RequestValidityShare = 0.75;
    private const double RequestDoseShare = 0.85;
    private const double RequestTimingCodeShare = 0.5;
    private const double AdministrationDosageShare = 0.95;

    // Authored (illustrative): one round rate for the rare maximum dose per day, on all orders and on hospital dispenses.
    private const double MaxDoseShare = 0.005;

    // A catalog order's share of all orders, which every order-level share lies within.
    private const double RequestCatalogShare = 1 - RequestCodedShare;

    private readonly MedicationRequestEmitter _requestEmitter;
    private readonly MedicationDispenseEmitter _hospitalDispenseEmitter;
    private readonly MedicationDispenseEmitter _edDispenseEmitter;
    private readonly MedicationStatementEmitter _edStatementEmitter;
    private readonly MedicationAdministrationEmitter _hospitalAdministrationEmitter;
    private readonly MedicationAdministrationEmitter _icuAdministrationEmitter;
    private readonly int _patientsPerFacility;

    private readonly StayVolume? _requests;
    private readonly StayVolume? _edDispenses;
    private readonly StayVolume? _edStatements;
    private readonly StayVolume? _icuAdministrations;
    private readonly ChildChain? _dispenses;
    private readonly ChildChain? _administrations;

    // Built exactly when a volume group picking from it is set: validation guarantees it then has a positive weight.
    private readonly Formulary? _formulary;
    private readonly CodedCatalog? _homeMedications;

    private readonly bool _edEndsBeforeAdmission;

    public MedicationsProvider(CohortShapes shapes, CohortModel model)
    {
        MedicationShape shape = shapes.Medication;
        _edEndsBeforeAdmission = model.Quirks.AppliesEdEndsBeforeAdmission;
        _requestEmitter = new MedicationRequestEmitter(shape.RequestProfile, shape.RequestIdentifierSystem);
        _hospitalDispenseEmitter = new MedicationDispenseEmitter(shape.HospitalDispenseProfile, shape.DispenseIdentifierSystem, medicationText: false);
        _edDispenseEmitter = new MedicationDispenseEmitter(shape.EdDispenseProfile, shape.DispenseIdentifierSystem, medicationText: true);
        _edStatementEmitter = new MedicationStatementEmitter(shape.EdStatementProfile, shape.StatementIdentifierSystem, shapes.LocalCodeSystem);
        _hospitalAdministrationEmitter = new MedicationAdministrationEmitter(shape.HospitalAdministrationProfile, shape.AdministrationIdentifierSystem, icu: false);
        _icuAdministrationEmitter = new MedicationAdministrationEmitter(shape.IcuAdministrationProfile, shape.AdministrationIdentifierSystem, icu: true);
        _patientsPerFacility = model.Topology.PatientsPerFacility;

        _requests = StayVolume.Create(model, VolumeGroupDefinition.Medication);
        _edDispenses = StayVolume.Create(model, VolumeGroupDefinition.EdMedication);
        _edStatements = StayVolume.Create(model, VolumeGroupDefinition.EdMedicationStatement);
        _icuAdministrations = StayVolume.Create(model, VolumeGroupDefinition.IcuMedication);
        _dispenses = ChildChain.Create(model.Chains, ChainNames.RequestToDispense);
        _administrations = ChildChain.Create(model.Chains, ChainNames.RequestToAdministration);

        _formulary = _requests is null && _edDispenses is null && _icuAdministrations is null ? null : Formulary.Create(model.Items);
        _homeMedications = _edStatements is null ? null : CodedCatalog.Create(model.Items.HomeMedication, "$.items.homeMedication");
    }

    public int ProviderId => ProviderIds.Medications;

    public string Name => "medications";

    public void Generate(PatientContext patient, IResourceWriter writer)
    {
        long facility = FacilityMath.Of(patient.PatientIndex, _patientsPerFacility);
        foreach (StaySkeleton stay in patient.Skeleton.Stays)
        {
            if (_requests is not null)
            {
                WriteRequests(patient, writer, facility, stay);
            }

            if (stay.EdArrivalEpoch is { } edArrival && stay.EdDepartEpoch is { } edDepart)
            {
                string edEncounterId = EncountersProvider.EdEncounterId(patient, stay.Ordinal);
                long edEnd = EncountersProvider.EdEnd(patient, stay.Ordinal, edArrival, edDepart, _edEndsBeforeAdmission);
                if (_edDispenses is not null)
                {
                    WriteEdDispenses(patient, writer, stay, edEncounterId, edArrival, edEnd);
                }

                if (_edStatements is not null)
                {
                    WriteEdStatements(patient, writer, stay, edEncounterId, edArrival, edEnd);
                }
            }

            if (_icuAdministrations is not null && stay.IcuStartEpoch is { } icuStart && stay.IcuEndEpoch is { } icuEnd)
            {
                WriteIcuAdministrations(patient, writer, stay, icuStart, icuEnd);
            }
        }
    }

    /// <summary>The administrations of each administered order <see cref="Generate"/> writes for <paramref name="patient"/>.</summary>
    internal IEnumerable<int> AdministrationCounts(PatientContext patient)
    {
        foreach (StaySkeleton stay in patient.Skeleton.Stays)
        {
            int orders = _requests?.Count(stay, patient.Uniform(ProviderId, RequestCountScope, (ulong)stay.Ordinal)) ?? 0;
            for (int n = 0; n < orders; n++)
            {
                ulong slot = PatientContext.Slot(stay.Ordinal, n);
                (FormularyEntry entry, long authoredOn) = Order(patient, stay, slot);
                int count = AdministrationCount(patient, slot, new DoseSchedule(authoredOn, stay.DischargeEpoch, entry.DosesPerDay));
                if (count > 0)
                {
                    yield return count;
                }
            }
        }
    }

    private static string LocalKey(int ordinal, string tag, int n) => string.Create(CultureInfo.InvariantCulture, $"stay:{ordinal}:{tag}:{n}");

    private static string ChildLocalKey(int ordinal, int n, string tag, int k) =>
        string.Create(CultureInfo.InvariantCulture, $"stay:{ordinal}:rx:{n}:{tag}:{k}");

    private static ulong ChildScope(ulong tag, int k) => tag | ((ulong)(uint)k << ChildIndexShift);

    private void WriteRequests(PatientContext patient, IResourceWriter writer, long facility, StaySkeleton stay)
    {
        int count = _requests!.Count(stay, patient.Uniform(ProviderId, RequestCountScope, (ulong)stay.Ordinal));
        if (count == 0)
        {
            return;
        }

        string encounterId = EncountersProvider.HospitalEncounterId(patient, stay.Ordinal);
        for (int n = 0; n < count; n++)
        {
            ulong slot = PatientContext.Slot(stay.Ordinal, n);
            (FormularyEntry entry, long authoredOn) = Order(patient, stay, slot);
            string key = LocalKey(stay.Ordinal, "rx", n);
            string id = patient.Id(ResourceKind.MedicationRequest, key);
            ResourceFaults faults = patient.Faults(ResourceKind.MedicationRequest, key, id);
            var request = new MedicationRequestValues(
                Id: id,
                IdentifierValue: patient.Identifier(ResourceKind.MedicationRequest, [stay.Ordinal, n]),
                MedicationId: null,
                Medication: entry.Concept,
                PatientId: patient.PatientId,
                EncounterId: encounterId,
                AuthoredOn: authoredOn,
                AuthoredPrecision: LeafFaults.Time(in faults));
            if (patient.Uniform(ProviderId, RequestFormScope, slot) >= RequestCodedShare)
            {
                request = request with
                {
                    MedicationId = entry.MedicationId(patient.Seed, facility),
                    Dosage = entry.Dosage,
                    DosageParts = RequestDosage(patient, slot),
                    ValidityEnd = CatalogOrderCarries(patient, RequestValidityScope, slot, RequestValidityShare) ? stay.DischargeEpoch : null,
                };
            }

            _requestEmitter.Write(in request, patient.Output);
            patient.Commit(ResourceKind.MedicationRequest, writer);

            if (_dispenses is { } dispenses && dispenses.HasChildren(patient.Uniform(ProviderId, DispenseChainScope, slot)))
            {
                WriteDispenses(patient, writer, stay, n, in request, entry, dispenses.Count(patient.Uniform(ProviderId, DispenseCountScope, slot)));
            }

            WriteAdministrations(patient, writer, stay, n, in request, entry);
        }
    }

    // What the order of slot is for and when it is authored.
    private (FormularyEntry Entry, long AuthoredOn) Order(PatientContext patient, StaySkeleton stay, ulong slot) => (
        _formulary!.Pick(patient.Uniform(ProviderId, RequestMedicationScope, slot)),
        StayVolume.Within(stay.AdmitEpoch, stay.DischargeEpoch, patient.Uniform(ProviderId, RequestAuthoredScope, slot)));

    // The administrations of the order of slot: 0 for one never administered.
    private int AdministrationCount(PatientContext patient, ulong slot, in DoseSchedule schedule) =>
        _administrations is { } administrations && administrations.HasChildren(patient.Uniform(ProviderId, AdministrationChainScope, slot))
            ? schedule.Count(administrations.Count(patient.Uniform(ProviderId, AdministrationCountScope, slot)))
            : 0;

    // Whether a catalog order of slot carries the element drawn at scope, of share of all orders.
    private bool CatalogOrderCarries(PatientContext patient, ulong scope, ulong slot, double share) =>
        patient.Uniform(ProviderId, scope, slot) < share / RequestCatalogShare;

    private RequestDosageParts RequestDosage(PatientContext patient, ulong slot) =>
        (CatalogOrderCarries(patient, RequestTimingCodeScope, slot, RequestTimingCodeShare) ? RequestDosageParts.TimingCode : RequestDosageParts.None)
        | (CatalogOrderCarries(patient, RequestDoseScope, slot, RequestDoseShare) ? RequestDosageParts.Dose : RequestDosageParts.None)
        | (CatalogOrderCarries(patient, RequestMaxDoseScope, slot, MaxDoseShare) ? RequestDosageParts.MaxDose : RequestDosageParts.None);

    private void WriteDispenses(PatientContext patient, IResourceWriter writer, StaySkeleton stay, int n, in MedicationRequestValues request, FormularyEntry entry, int count)
    {
        ulong slot = PatientContext.Slot(stay.Ordinal, n);
        for (int k = 0; k < count; k++)
        {
            string key = ChildLocalKey(stay.Ordinal, n, "disp", k);
            string id = patient.Id(ResourceKind.HospitalMedicationDispense, key);
            ResourceFaults faults = patient.Faults(ResourceKind.HospitalMedicationDispense, key, id);
            var values = new MedicationDispenseValues(
                Id: id,
                IdentifierValue: patient.Identifier(ResourceKind.HospitalMedicationDispense, [stay.Ordinal, n, k]),
                Medication: entry.Concept,
                PatientId: patient.PatientId,
                EncounterId: request.EncounterId,
                AuthorizingPrescriptionId: request.Id,
                WhenHandedOver: StayVolume.Within(request.AuthoredOn, stay.DischargeEpoch, patient.Uniform(ProviderId, ChildScope(DispenseTimeTag, k), slot)),
                HandedOverPrecision: LeafFaults.Time(in faults),
                Dosage: entry.Dosage,
                MaxDose: patient.Uniform(ProviderId, ChildScope(DispenseMaxDoseTag, k), slot) < MaxDoseShare);
            _hospitalDispenseEmitter.Write(in values, patient.Output);
            patient.Commit(ResourceKind.HospitalMedicationDispense, writer);
        }
    }

    private void WriteAdministrations(PatientContext patient, IResourceWriter writer, StaySkeleton stay, int n, in MedicationRequestValues request, FormularyEntry entry)
    {
        ulong slot = PatientContext.Slot(stay.Ordinal, n);
        var schedule = new DoseSchedule(request.AuthoredOn, stay.DischargeEpoch, entry.DosesPerDay);
        int count = AdministrationCount(patient, slot, in schedule);
        for (int k = 0; k < count; k++)
        {
            string key = ChildLocalKey(stay.Ordinal, n, "admin", k);
            string id = patient.Id(ResourceKind.HospitalMedicationAdministration, key);
            ResourceFaults faults = patient.Faults(ResourceKind.HospitalMedicationAdministration, key, id);
            var values = new MedicationAdministrationValues(
                Id: id,
                IdentifierValue: patient.Identifier(ResourceKind.HospitalMedicationAdministration, [stay.Ordinal, n, k]),
                Medication: entry.Concept,
                PatientId: patient.PatientId,
                EncounterId: request.EncounterId,
                EffectiveStart: schedule.GivenAt(k, patient.Uniform(ProviderId, ChildScope(AdministrationTimeTag, k), slot)),
                EffectiveEnd: null,
                RequestId: request.Id,
                EffectivePrecision: LeafFaults.Time(in faults),
                Dosage: patient.Uniform(ProviderId, ChildScope(AdministrationDosageTag, k), slot) < AdministrationDosageShare ? entry.Dosage : null);
            _hospitalAdministrationEmitter.Write(in values, patient.Output);
            patient.Commit(ResourceKind.HospitalMedicationAdministration, writer);
        }
    }

    private void WriteEdDispenses(
        PatientContext patient, IResourceWriter writer, StaySkeleton stay, string encounterId, long edArrival, long edEnd)
    {
        int count = _edDispenses!.Count(stay, patient.Uniform(ProviderId, EdDispenseCountScope, (ulong)stay.Ordinal));
        for (int n = 0; n < count; n++)
        {
            ulong slot = PatientContext.Slot(stay.Ordinal, n);
            string key = LocalKey(stay.Ordinal, "ed-rx", n);
            string id = patient.Id(ResourceKind.EdMedicationDispense, key);
            ResourceFaults faults = patient.Faults(ResourceKind.EdMedicationDispense, key, id);
            var values = new MedicationDispenseValues(
                Id: id,
                IdentifierValue: patient.Identifier(ResourceKind.EdMedicationDispense, [stay.Ordinal, n]),
                Medication: _formulary!.Pick(patient.Uniform(ProviderId, EdDispenseMedicationScope, slot)).Concept,
                PatientId: patient.PatientId,
                EncounterId: encounterId,
                AuthorizingPrescriptionId: null,
                WhenHandedOver: StayVolume.Within(edArrival, edEnd, patient.Uniform(ProviderId, EdDispenseTimeScope, slot)),
                HandedOverPrecision: LeafFaults.Time(in faults));
            _edDispenseEmitter.Write(in values, patient.Output);
            patient.Commit(ResourceKind.EdMedicationDispense, writer);
        }
    }

    private void WriteEdStatements(PatientContext patient, IResourceWriter writer, StaySkeleton stay, string encounterId, long edArrival, long edEnd)
    {
        CodedCatalog codes = _homeMedications!;
        int count = Math.Min(_edStatements!.Count(stay, patient.Uniform(ProviderId, EdStatementCountScope, (ulong)stay.Ordinal)), codes.PositiveCount);
        if (count == 0)
        {
            return;
        }

        long asserted = StayVolume.Within(edArrival, edEnd, patient.Uniform(ProviderId, EdStatementTimeScope, (ulong)stay.Ordinal));
        var taken = new bool[codes.Count];
        for (int n = 0; n < count; n++)
        {
            int code = codes.PickDistinct(patient.Uniform(ProviderId, EdStatementCodeScope, PatientContext.Slot(stay.Ordinal, n)), taken);
            string key = LocalKey(stay.Ordinal, "ed-stmt", n);
            string id = patient.Id(ResourceKind.EdMedicationStatement, key);
            ResourceFaults faults = patient.Faults(ResourceKind.EdMedicationStatement, key, id);
            var values = new MedicationStatementValues(
                Id: id,
                IdentifierValue: patient.Identifier(ResourceKind.EdMedicationStatement, [stay.Ordinal, n]),
                Code: codes.Code(code),
                Display: faults.Inject(FaultKind.PlaceholderText) ? FaultValues.Placeholder : LeafFaults.Text(in faults, codes.Display(code)),
                PatientId: patient.PatientId,
                EncounterId: encounterId,
                DateAsserted: asserted,
                CodeForm: LeafFaults.Code(in faults, freeText: true),
                DateAssertedPrecision: LeafFaults.Time(in faults),
                System: codes.System(code));
            _edStatementEmitter.Write(in values, patient.Output);
            patient.Commit(ResourceKind.EdMedicationStatement, writer);
        }
    }

    private void WriteIcuAdministrations(PatientContext patient, IResourceWriter writer, StaySkeleton stay, long icuStart, long icuEnd)
    {
        int count = _icuAdministrations!.Count(stay, patient.Uniform(ProviderId, IcuAdministrationCountScope, (ulong)stay.Ordinal));
        if (count == 0)
        {
            return;
        }

        string encounterId = EncountersProvider.IcuEncounterId(patient, stay.Ordinal);
        for (int n = 0; n < count; n++)
        {
            ulong slot = PatientContext.Slot(stay.Ordinal, n);
            FormularyEntry entry = _formulary!.Pick(patient.Uniform(ProviderId, IcuAdministrationMedicationScope, slot));
            double startDraw = patient.Uniform(ProviderId, IcuAdministrationStartScope, slot);
            long start = StayVolume.Within(icuStart, icuEnd, startDraw);
            long? end = null;
            ScaledDecimal? given = null;
            if (entry.Infusion is { } infusion)
            {
                (start, end, given) = infusion.Within(icuStart, icuEnd, startDraw);
            }

            string key = LocalKey(stay.Ordinal, "icu-admin", n);
            string id = patient.Id(ResourceKind.IcuMedicationAdministration, key);
            ResourceFaults faults = patient.Faults(ResourceKind.IcuMedicationAdministration, key, id);
            var values = new MedicationAdministrationValues(
                Id: id,
                IdentifierValue: patient.Identifier(ResourceKind.IcuMedicationAdministration, [stay.Ordinal, n]),
                Medication: entry.Concept,
                PatientId: patient.PatientId,
                EncounterId: encounterId,
                EffectiveStart: start,
                EffectiveEnd: end,
                RequestId: null,
                EffectivePrecision: LeafFaults.Time(in faults),
                Dosage: entry.Dosage,
                DoseGiven: given);
            _icuAdministrationEmitter.Write(in values, patient.Output);
            patient.Commit(ResourceKind.IcuMedicationAdministration, writer);
        }
    }
}
