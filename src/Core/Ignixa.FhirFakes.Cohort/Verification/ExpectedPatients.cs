// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.DataQuality;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Verification;

/// <summary>
/// The share of a model's patients expected to show each cell the learner may suppress, so that a verifier can tell a cell
/// too thin to learn from one the sample wrongly lacks. A pure function of the model: the engine's own skeletons and event
/// counts over patients of a fixed seed, and the chance that a patient's events show the cell.
/// </summary>
/// <remarks>
/// <para>Shares are lower bounds where they are not exact: a code picked without repeats is taken as picked with them, a
/// record that any fault could spoil for the learner as not showing its cell, and a patient whose resources of a kind
/// <c>volumes.maxResourcesPerPatient</c> cuts as showing none of that kind.</para>
/// <para><see cref="CutKinds"/> are the kinds that cap cuts for some patient.</para>
/// </remarks>
internal sealed class ExpectedPatients
{
    private const ulong Seed = 0x7061_7469_656E_7473; // "patients"
    private const int Patients = 2_000;

    // Quantiles averaged over for a chain's children.
    private const int ChildQuantiles = 64;

    // Two records of one stay give a pair, but a baseline also needs a third (BaselineAnalyzer).
    private const int BaselineRecords = 3;

    // Faults after which a record still shows its code, display, unit, value and time as the learner reads them.
    private static readonly FaultKind[] HarmlessFaults =
        [FaultKind.FloatNoise, FaultKind.ExactDuplicate, FaultKind.DuplicateIdentifier, FaultKind.CorrectedStatus, FaultKind.BoilerplateNarrative];

    // The kinds that pick from the formulary; the others give an order's pick.
    private static readonly ResourceKind[] FormularyKinds =
        [ResourceKind.MedicationRequest, ResourceKind.EdMedicationDispense, ResourceKind.IcuMedicationAdministration];

    private readonly CohortModel _model;
    private readonly SimulatedPatient[] _patients;

    public ExpectedPatients(EffectiveModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model.Model;
        _patients = Simulate(model);
        if (_model.Volumes.MaxResourcesPerPatient is { } cap)
        {
            double given = SimulatedAdministrations.MeanPerOrder(model);
            foreach (SimulatedPatient patient in _patients)
            {
                MarkCut(patient, cap, given);
            }
        }

        CutKinds = _patients.SelectMany(patient => patient.Cut).ToHashSet();
    }

    /// <summary>The kinds <c>volumes.maxResourcesPerPatient</c> cuts for some patient.</summary>
    public IReadOnlySet<ResourceKind> CutKinds { get; }

    /// <summary>The share of cultures that grow: each test's positivity, or the chain share where it has none, by test weight.</summary>
    public static double CultureGrowthShare(CohortModel model)
    {
        double chainShare = model.Chains.GetValueOrDefault(ChainNames.TestToOrganism)?.Share ?? 0;
        MicroTestSpec[] tests = [.. model.Items.MicroTest.Values.Where(test => test.Weight > 0)];
        double total = tests.Sum(test => test.Weight);
        return total > 0 ? tests.Sum(test => test.Weight * (test.Positivity ?? chainShare)) / total : chainShare;
    }

    /// <summary>Patients readmitted, so with a gap between stays.</summary>
    public double WithGap() => Mean(patient => patient.Stays > 1 ? 1 : 0);

    /// <summary>Patients with a stay in the <paramref name="scope"/> (a hospital stay, an ED visit or an ICU stay).</summary>
    public double WithEncounter(VolumeScope scope) => Mean(patient => patient.Encounters(scope) > 0 ? 1 : 0);

    /// <summary>Patients with a stay lacking an encounter of the <paramref name="scope"/>.</summary>
    public double WithoutEncounter(VolumeScope scope) => Mean(patient => patient.Encounters(scope) < patient.Stays ? 1 : 0);

    /// <summary>
    /// Patients with an encounter the <paramref name="group"/> counts, or with an event of it, in the thinnest of the
    /// learner's LOS bins; a bin the model gives no event is not thin for that.
    /// </summary>
    public double InThinnestBin(VolumeGroupDefinition group) => StayCensus.LosBins.Keys.Min(bin => Thinner(
        Mean(patient => patient.HasEvent(group, bin) ? 1 : 0), Mean(patient => patient.Bins.Contains((group.Scope, bin)) ? 1 : 0)));

    /// <summary>The thinner of two groups of patients the learner suppresses a cell by, where a group no patient is in is no reason to.</summary>
    public static double Thinner(double first, double second) => first == 0 ? second : second == 0 ? first : Math.Min(first, second);

    /// <summary>Patients admitted from a source drawn with probability <paramref name="share"/> for a stay without an ED visit.</summary>
    public double WithAdmitSource(double share) => Mean(patient => Any(share, patient.Stays - patient.EdVisits));

    /// <summary>Patients discharged to a disposition drawn with probability <paramref name="share"/> for a stay not ending in death.</summary>
    public double WithDisposition(double share) =>
        Mean(patient => Any(share * Legible(ResourceKind.HospitalEncounter), patient.Stays - (patient.Dies ? 1 : 0)));

    /// <summary>
    /// Patients with a parent of the chain that has (<paramref name="hit"/>) or lacks a child; of those with one, a share
    /// <paramref name="of"/>.
    /// </summary>
    public double WithChainParent(string chain, bool hit, double of = 1)
    {
        double share = _model.Chains.GetValueOrDefault(chain)?.Share ?? 0;
        double growth = CultureGrowthShare(_model);
        return chain switch
        {
            ChainNames.TestToOrganism => WithEvent(ResourceKind.MicrobiologyTestObservation, hit ? growth * of : 1 - growth),
            ChainNames.OrganismToSusceptibility => WithEvent(ResourceKind.MicrobiologyOrganismObservation, growth * (hit ? share * of : 1 - share)),
            _ => WithEvent(ResourceKind.MedicationRequest, hit ? share * of : 1 - share),
        };
    }

    /// <summary>Patients with a value of item <paramref name="code"/> of a measured kind.</summary>
    public double WithMeasured(ResourceKind kind, string code) => WithEvent(kind, MeasuredChance(kind, code));

    /// <summary>Patients with three values of the item in one stay, enough to inform its baseline.</summary>
    public double WithBaseline(ResourceKind kind, string code)
    {
        double chance = MeasuredChance(kind, code);
        VolumeGroupDefinition group = GroupOf(kind);
        return Mean(patient => patient.Cut.Contains(kind) ? 0 : AtLeast(BaselineRecords, chance, patient.Most(group)));
    }

    /// <summary>The mean values of the item over the patients who have any.</summary>
    public double MeasuredPerPatient(ResourceKind kind, string code)
    {
        double patients = WithMeasured(kind, code);
        return patients > 0 ? MeasuredChance(kind, code) * Mean(patient => patient.Events(GroupOf(kind))) / patients : 0;
    }

    /// <summary>Patients with a draw of the panel.</summary>
    public double WithPanel(string panel) =>
        WithEvent(ResourceKind.LabObservation, PanelShare(name => name == panel) * Square(Performed(ResourceKind.LabObservation) * Legible(ResourceKind.LabObservation)));

    /// <summary>Patients with a pick of <paramref name="code"/> from the coded catalog <paramref name="catalog"/>, 0 for a catalog the engine does not pick from.</summary>
    public double WithCode(string catalog, string code)
    {
        ItemsSection items = _model.Items;
        return catalog switch
        {
            "diagnosis" => Picked([ResourceKind.HospitalCondition, ResourceKind.EdCondition], Share(items.Diagnosis, code, item => item.Weight)),
            "procedure" => Picked([ResourceKind.HospitalProcedure], Share(items.Procedure, code, item => item.Weight)),
            "edProcedure" => Picked([ResourceKind.EdProcedure], Share(items.EdProcedure, code, item => item.Weight)),
            "icuProcedure" => Picked([ResourceKind.IcuProcedure], Share(items.IcuProcedure, code, item => item.Weight)),
            "datetimeEvent" => Picked([ResourceKind.IcuProcedureDatetimeObservation], Share(items.DatetimeEvent, code, item => item.Weight)),
            "homeMedication" => Picked([ResourceKind.EdMedicationStatement], Share(items.HomeMedication, code, item => item.Weight)),
            "drug" => Picked(FormularyKinds, Share(items.Drug, code, item => item.Weight) * DrugShare()),
            "microTest" => Picked([ResourceKind.MicrobiologyTestObservation], Share(items.MicroTest, code, item => item.Weight)),
            "organism" => WithEvent(
                ResourceKind.MicrobiologyOrganismObservation,
                CultureGrowthShare(_model) * AnyChild(ChainNames.TestToOrganism, Share(items.Organism, code, item => item.Weight))),
            "antibiotic" => WithSusceptibility(code, share: 1),
            _ => 0,
        };
    }

    /// <summary>Patients with an order, ED dispense or ICU administration of compound <paramref name="name"/>.</summary>
    public double WithCompound(string name) => Picked(FormularyKinds, Share(_model.Items.Compound, name, item => item.Weight) * (1 - DrugShare()));

    /// <summary>Patients with a culture by test <paramref name="code"/> that grew (<paramref name="grew"/>) or did not.</summary>
    public double WithCulture(string code, bool grew)
    {
        double positivity = _model.Items.MicroTest[code].Positivity ?? _model.Chains.GetValueOrDefault(ChainNames.TestToOrganism)?.Share ?? 0;
        return WithEvent(
            ResourceKind.MicrobiologyTestObservation, Share(_model.Items.MicroTest, code, item => item.Weight) * (grew ? positivity : 1 - positivity));
    }

    /// <summary>Patients with a susceptibility to antibiotic <paramref name="code"/> whose result has probability <paramref name="share"/>.</summary>
    public double WithSusceptibility(string code, double share) => WithEvent(
        ResourceKind.MicrobiologySusceptibilityObservation,
        CultureGrowthShare(_model)
            * (_model.Chains.GetValueOrDefault(ChainNames.OrganismToSusceptibility)?.Share ?? 0)
            * AnyChild(ChainNames.OrganismToSusceptibility, Share(_model.Items.Antibiotic, code, item => item.Weight) * share));

    /// <summary>
    /// Patients with a record of <paramref name="kind"/> showing what each record shows with probability
    /// <paramref name="rate"/>; 0 for a kind of no patient. A chain's parent is taken to have one child.
    /// </summary>
    public double WithRecord(ResourceKind kind, double rate) => kind switch
    {
        ResourceKind.Patient => rate,
        ResourceKind.HospitalEncounter => Mean(patient => Any(rate, patient.Stays)),
        ResourceKind.EdEncounter => Mean(patient => Any(rate, patient.EdVisits)),
        ResourceKind.IcuEncounter => Mean(patient => Any(rate, patient.IcuStays)),
        ResourceKind.LabObservation => WithEvent(kind, PanelMean(panel => Any(rate, panel.Items.Count))),
        ResourceKind.EdObservation or ResourceKind.EdVitalSignsObservation or ResourceKind.IcuChartObservation or ResourceKind.IcuOutputObservation =>
            WithEvent(kind, Any(rate, _model.Items.MeasuredCatalogs().Single(catalog => catalog.Kind == kind).Catalog.Count)),
        ResourceKind.HospitalMedicationDispense => WithEvent(kind, rate * (_model.Chains.GetValueOrDefault(ChainNames.RequestToDispense)?.Share ?? 0)),
        ResourceKind.HospitalMedicationAdministration => WithEvent(kind, rate * (_model.Chains.GetValueOrDefault(ChainNames.RequestToAdministration)?.Share ?? 0)),
        ResourceKind.MicrobiologyOrganismObservation => WithEvent(kind, rate * CultureGrowthShare(_model)),
        ResourceKind.MicrobiologySusceptibilityObservation =>
            WithEvent(kind, rate * CultureGrowthShare(_model) * (_model.Chains.GetValueOrDefault(ChainNames.OrganismToSusceptibility)?.Share ?? 0)),
        ResourceKind.Organization or ResourceKind.Location or ResourceKind.MedicationCatalogEntry or ResourceKind.CompoundMedication => 0,
        _ => WithEvent(kind, rate),
    };

    private static double Any(double chance, int trials) => 1 - BaselineAnalyzer.Power(1 - chance, trials);

    private static double Square(double x) => x * x;

    // P(X ≥ least) for X binomial over trials.
    private static double AtLeast(int least, double chance, int trials)
    {
        double fewer = 0;
        double ways = 1;
        for (int k = 0; k < Math.Min(least, trials + 1); k++)
        {
            fewer += ways * BaselineAnalyzer.Power(chance, k) * BaselineAnalyzer.Power(1 - chance, trials - k);
            ways *= (double)(trials - k) / (k + 1);
        }

        return Math.Max(0, 1 - fewer);
    }

    private static double Share<T>(IReadOnlyDictionary<string, T> catalog, string code, Func<T, double> weight) =>
        catalog.TryGetValue(code, out T? entry) && catalog.Values.Sum(weight) is var total and > 0 ? weight(entry) / total : 0;

    // The group whose events a kind's records come from.
    private static VolumeGroupDefinition GroupOf(ResourceKind kind) => kind switch
    {
        ResourceKind.LabSpecimen => VolumeGroupDefinition.Lab,
        ResourceKind.HospitalMedicationDispense or ResourceKind.HospitalMedicationAdministration => VolumeGroupDefinition.Medication,
        ResourceKind.MicrobiologySpecimen or ResourceKind.MicrobiologyOrganismObservation or ResourceKind.MicrobiologySusceptibilityObservation =>
            VolumeGroupDefinition.Microbiology,
        _ => VolumeGroupDefinition.All.Single(definition => definition.Kind == kind),
    };

    private static SimulatedPatient[] Simulate(EffectiveModel model)
    {
        var sampler = new SkeletonSampler(model);
        StayVolume?[] volumes = [.. VolumeGroupDefinition.All.Select(definition => StayVolume.Create(model.Model, definition))];
        var losBins = new LosBinner(StayCensus.LosBins);
        var patients = new SimulatedPatient[Patients];
        for (int i = 0; i < patients.Length; i++)
        {
            PatientSkeleton skeleton = sampler.Sample(Seed, i);
            var patient = new SimulatedPatient { Stays = skeleton.Stays.Count, Dies = skeleton.DeceasedEpoch is not null };
            foreach (StaySkeleton stay in skeleton.Stays)
            {
                patient.Enter(stay, losBins);
                for (int group = 0; group < volumes.Length; group++)
                {
                    VolumeScope scope = VolumeGroupDefinition.All[group].Scope;
                    bool drawn = scope switch
                    {
                        VolumeScope.EdVisit => stay.EdArrivalEpoch is not null,
                        VolumeScope.IcuStay => stay.IcuStartEpoch is not null,
                        _ => true,
                    };
                    if (drawn && volumes[group] is { } volume)
                    {
                        string bin = losBins.Bin(scope == VolumeScope.IcuStay ? Days(stay.IcuStartEpoch!.Value, stay.IcuEndEpoch!.Value) : Days(stay.AdmitEpoch, stay.DischargeEpoch));
                        patient.Add(group, bin, volume.Count(stay, KeyedRandom.Uniform(new DrawKey(Seed, i, group + 1, 0, (ulong)stay.Ordinal))));
                    }
                }
            }

            patients[i] = patient;
        }

        return patients;
    }

    private static double Days(long start, long end) => (end - start) / (double)Primitives.CivilCalendar.SecondsPerDay;

    private double Mean(Func<SimulatedPatient, double> chance) => _patients.Average(chance);

    // Patients with an event of the kind's group that shows the cell with probability chance, their kind uncut.
    private double WithEvent(ResourceKind kind, double chance)
    {
        VolumeGroupDefinition group = GroupOf(kind);
        return Mean(patient => patient.Cut.Contains(kind) ? 0 : Any(chance, patient.Events(group)));
    }

    // Patients with a pick, of probability share, among the events of any of the kinds.
    private double Picked(ResourceKind[] kinds, double share)
    {
        (ResourceKind Kind, VolumeGroupDefinition Group, double Chance)[] picks = [.. kinds.Select(kind => (kind, GroupOf(kind), share * Legible(kind)))];
        return Mean(patient => 1 - picks.Aggregate(
            1.0, (none, pick) => patient.Cut.Contains(pick.Kind) ? none : none * BaselineAnalyzer.Power(1 - pick.Chance, patient.Events(pick.Group))));
    }

    // The least chance that a record of the kind is written as the learner reads it, whatever faults it is rated for.
    private double Legible(ResourceKind kind) => Math.Max(0, 1 - _model.Messiness.Faults
        .Where(fault => !HarmlessFaults.Any(harmless => harmless.ToString() == fault.Key))
        .Sum(fault => Math.Min(1, _model.Messiness.Scale * fault.Value.GetValueOrDefault(ResourceKinds.Get(kind).Name))));

    private static double Performed(ResourceKind kind) => kind switch
    {
        ResourceKind.LabObservation => 1 - LabsProvider.RejectedSpecimenShare,
        ResourceKind.EdVitalSignsObservation => 1 - ChartingProvider.EdVitalSignsNotPerformedShare,
        _ => 1,
    };

    private double MeasuredChance(ResourceKind kind, string code) =>
        (kind == ResourceKind.LabObservation ? PanelMean(panel => panel.Items.Contains(code, StringComparer.Ordinal) ? 1 : 0) : 1) * Performed(kind) * Legible(kind);

    private double PanelShare(Func<string, bool> chosen) =>
        _model.Panels.Where(panel => chosen(panel.Key)).Sum(panel => panel.Value.Weight) / _model.Panels.Values.Sum(panel => panel.Weight);

    private double PanelMean(Func<PanelSpec, double> of) =>
        _model.Panels.Values.Sum(panel => panel.Weight * of(panel)) / _model.Panels.Values.Sum(panel => panel.Weight);

    // The chance that a chained parent has a child showing what each shows with probability chance.
    private double AnyChild(string chain, double chance) =>
        _model.Chains.TryGetValue(chain, out ChainSpec? spec) ? MeanChildren(spec, count => Any(chance, count)) : 0;

    private static double MeanChildren(ChainSpec chain, Func<int, double> of)
    {
        IDistribution children = DistributionFactory.Create(chain.Children, ModelPath.Root);
        return Enumerable.Range(0, ChildQuantiles).Average(i => of((int)Math.Round(children.Sample((i + 0.5) / ChildQuantiles), MidpointRounding.AwayFromZero)));
    }

    // Marks the kinds the cap cuts, from the patient's expected resources of every kind cut as the engine cuts them.
    private void MarkCut(SimulatedPatient patient, long cap, double administrationsPerOrder)
    {
        var expected = new NullResourceWriter();
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            for (long i = (long)Math.Round(Resources(info.Kind), MidpointRounding.AwayFromZero); i > 0; i--)
            {
                expected.Write(info.Kind, []);
            }
        }

        if (expected.TotalResources <= cap)
        {
            return;
        }

        var kept = new NullResourceWriter();
        TruncatingResourceWriter truncating = TruncatingResourceWriter.ForCap(expected, cap, kept, ledger: null);
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            for (long i = expected.Resources(info.Kind); i > 0; i--)
            {
                truncating.Write(info.Kind, []);
            }

            if (kept.Resources(info.Kind) < expected.Resources(info.Kind))
            {
                patient.Cut.Add(info.Kind);
            }
        }

        double Resources(ResourceKind kind) => kind switch
        {
            ResourceKind.Organization or ResourceKind.Location or ResourceKind.MedicationCatalogEntry or ResourceKind.CompoundMedication => 0,
            ResourceKind.Patient => 1,
            ResourceKind.HospitalEncounter => patient.Stays,
            ResourceKind.EdEncounter => patient.EdVisits,
            ResourceKind.IcuEncounter => patient.IcuStays,
            _ => patient.Events(GroupOf(kind)) * PerEvent(kind, administrationsPerOrder),
        };
    }

    // The mean records of the kind per event of its group.
    private double PerEvent(ResourceKind kind, double administrationsPerOrder) => kind switch
    {
        ResourceKind.LabObservation => PanelMean(panel => panel.Items.Count),
        ResourceKind.EdObservation or ResourceKind.EdVitalSignsObservation or ResourceKind.IcuChartObservation or ResourceKind.IcuOutputObservation =>
            _model.Items.MeasuredCatalogs().Single(catalog => catalog.Kind == kind).Catalog.Count,
        ResourceKind.HospitalMedicationDispense => Children(ChainNames.RequestToDispense),
        ResourceKind.HospitalMedicationAdministration => (_model.Chains.GetValueOrDefault(ChainNames.RequestToAdministration)?.Share ?? 0) * administrationsPerOrder,
        ResourceKind.MicrobiologyOrganismObservation => Organisms(),
        ResourceKind.MicrobiologySusceptibilityObservation => Organisms() * Children(ChainNames.OrganismToSusceptibility),
        _ => 1,
    };

    // The share of formulary picks that are single drugs rather than compounds.
    private double DrugShare()
    {
        double drugs = _model.Items.Drug.Values.Sum(drug => drug.Weight);
        double compounds = _model.Items.Compound.Values.Sum(compound => compound.Weight);
        return drugs + compounds > 0 ? drugs / (drugs + compounds) : 1;
    }

    private double Organisms() =>
        _model.Chains.TryGetValue(ChainNames.TestToOrganism, out ChainSpec? chain) ? CultureGrowthShare(_model) * MeanChildren(chain, count => count) : 0;

    private double Children(string name) => _model.Chains.TryGetValue(name, out ChainSpec? chain) ? chain.Share * MeanChildren(chain, count => count) : 0;

    // One simulated patient: its encounters, the events of every volume group and the kinds the cap cuts.
    private sealed class SimulatedPatient
    {
        private readonly int[] _events = new int[VolumeGroupDefinition.All.Count];
        private readonly int[] _most = new int[VolumeGroupDefinition.All.Count];
        private readonly HashSet<(int Group, string Bin)> _eventBins = [];

        public required int Stays { get; init; }

        public required bool Dies { get; init; }

        public int EdVisits { get; private set; }

        public int IcuStays { get; private set; }

        // The learner's LOS bins the patient's encounters of each scope fall in.
        public HashSet<(VolumeScope Scope, string Bin)> Bins { get; } = [];

        public HashSet<ResourceKind> Cut { get; } = [];

        public int Encounters(VolumeScope scope) => scope switch
        {
            VolumeScope.EdVisit => EdVisits,
            VolumeScope.IcuStay => IcuStays,
            _ => Stays,
        };

        public int Events(VolumeGroupDefinition group) => _events[IndexOf(group)];

        // The most events of the group in one encounter.
        public int Most(VolumeGroupDefinition group) => _most[IndexOf(group)];

        // Whether an encounter in the LOS bin has an event of the group.
        public bool HasEvent(VolumeGroupDefinition group, string bin) => _eventBins.Contains((IndexOf(group), bin));

        public void Add(int group, string bin, int events)
        {
            if (events > 0)
            {
                _eventBins.Add((group, bin));
            }

            _events[group] += events;
            _most[group] = Math.Max(_most[group], events);
        }

        public void Enter(StaySkeleton stay, LosBinner bins)
        {
            string bin = bins.Bin(Days(stay.AdmitEpoch, stay.DischargeEpoch));
            Bins.Add((VolumeScope.HospitalStay, bin));
            if (stay.EdArrivalEpoch is not null)
            {
                EdVisits++;
                Bins.Add((VolumeScope.EdVisit, bin));
            }

            if (stay.IcuStartEpoch is { } start && stay.IcuEndEpoch is { } end)
            {
                IcuStays++;
                Bins.Add((VolumeScope.IcuStay, bins.Bin(Days(start, end))));
            }
        }


        private static int IndexOf(VolumeGroupDefinition group)
        {
            for (int i = 0; i < VolumeGroupDefinition.All.Count; i++)
            {
                if (ReferenceEquals(VolumeGroupDefinition.All[i], group))
                {
                    return i;
                }
            }

            throw new ArgumentException("Not a volume group.", nameof(group));
        }
    }
}
