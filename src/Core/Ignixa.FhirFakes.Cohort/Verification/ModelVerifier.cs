// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Verification;

/// <summary>
/// Diffs a layer learned from a sample (<see cref="ModelLearner.Complete"/>) against the model the sample is meant to
/// follow, section by section, and returns every check (<see cref="VerificationReport"/>). Pure: no I/O, and the same
/// inputs give the same report.
/// </summary>
/// <remarks>
/// <para>The learned input is the learner's raw layer, not a model merged from it: a merged model would fill every cell
/// the learner suppressed or never saw with a base value, and a suppressed cell would pass as a perfect match. Here a
/// cell absent from the layer fails when the model shows it in so many of the sample's patients (<see cref="ExpectedPatients"/>,
/// less <c>z</c> standard errors) that the learner would have written it, and is skipped otherwise (<c>skipped: suppressed</c>
/// when its section suppressed any cell, else <c>skipped: not observed in the sample</c>; a lab item in no panel, which the
/// engine never draws, and its baseline are <c>skipped: in no panel, so the engine never draws it</c>). The layer must be
/// learned for the expected model's panels with <c>ModelLearner.ForVerification(kinds, options, expected.Model)</c>, which
/// weighs the sample over them and never derives panels of its own, and hold exact support
/// (<c>ModelLearner.CompleteExact</c>); a layer whose panels were derived (<c>support.panels.definitions</c>
/// <c>corpus</c>) fails the panel check rather than comparing different panels that share a name.</para>
/// <para>Each comparison is against what the engine writes under the model, not the raw table: values rounded to the
/// item's decimals or to whole counts (a tolerance of half a unit, <see cref="NumericCdf.KolmogorovSmirnov"/>), counts
/// scaled by their density and capped at the catalog size where codes are distinct, administrations as many as an order's
/// frequency gives before the discharge (<see cref="SimulatedAdministrations"/>), ICU stays clamped to their hospital
/// stay, a culture's growth driven by its test's positivity, and correlations and baselines as the fidelity tier applies
/// them (none under <c>independent</c>, shares only under <c>baseline</c>, and under <c>correlated</c> a panel's
/// correlation as the baselines and the AR(1) chains dilute it). Where <c>volumes.maxResourcesPerPatient</c> cuts a kind,
/// its counts, chains and baselines are not the model's own and are skipped with that reason.</para>
/// <para>A check's threshold is its kind's floor (<see cref="VerificationThresholds"/>) plus <c>z</c> standard errors of
/// sampling over the exact counts the learner records for the cell (<see cref="CellSupport"/>,
/// <c>support.&lt;section&gt;.cells</c>): patients for tables, correlations and baselines, whose values cluster by patient;
/// records (trials, picks) for shares and weights, which are drawn independently. The allowance shrinks as 1/√n, so the
/// same thresholds hold a small sample loosely and a large one tightly. A baseline adds the learner's own standard error of
/// lag-1 (<c>support.baselines.errors</c>), which the few pairs of short stays make large. A cell without recorded counts (a
/// layer from an older learner) is taken to rest on <c>minPatientsPerCell</c>, the least a written cell rests on. When the
/// allowance
/// leaves the check unable to fail (a threshold of 0.5 or more on a probability-scale difference, or a table's sampling
/// band of half the distribution), the check is skipped as not identifiable rather than passed.</para>
/// <para>Checks, in order: population, timeline, topology (tables, shares, categoricals); volume count percentiles per
/// group and LOS bin; chain shares and children; measured items' tables and coded catalogs' weights, positivity and
/// resistance; panel weights and correlations; baselines; every catalogued fault's rate on every kind it applies to
/// (against <c>min(1, scale · rate)</c>, a share over the fault's trials), then the messiness the learner could not
/// classify (<c>support.messiness.unclassified</c>), each path a warning that never fails verification; the
/// reference-integrity census (<c>support.references</c>); and the closed-catalogue check
/// (<c>support.unresolvedRecords</c>).</para>
/// </remarks>
internal sealed class ModelVerifier
{
    private const string SuppressedReason = "suppressed";
    private const string NotObservedReason = "not observed in the sample";
    private const string TooFewReason = "too few patients to verify at this sample size";
    private const string NotIdentifiableReason = "not identifiable at this sample size";
    private const string NeverDrawnReason = "in no panel, so the engine never draws it";
    private const string RedrawnReason = "duplicate-identifier copies break the item's chain too often to read it";
    private const string NoEncounterReason = "the model has no encounter it is counted on";
    private const string CutReason = "volumes.maxResourcesPerPatient cuts it";
    private const string UnknownCodesReason = "the sample also draws codes too thin to name that the model's catalog, which caps the count, does not hold";
    private const string Support = SectionSupport.SupportProperty;

    // Math.Round's limit.
    private const int MaxRoundDigits = 15;

    // Records a fault cannot show on whatever the others do (a unit without a variant spelling, a kind of record without the
    // field) thin its hits; the share of them taken to be left when judging whether enough patients show it.
    private const double ShowableFaults = 0.5;

    // A duplicate-identifier copy holds a value drawn anew at its original's instant, which breaks the item's chain there:
    // the learned lag-1 of a slow item (0.95) falls about 0.15 per percent of copies, past the baselines threshold (0.1)
    // above this rate, five times the default model's.
    private const double MaxRedrawnValues = 0.005;

    // Per fault, those that win a field they compete for (LeafFaults), so it can only show on the records they left.
    private static readonly Dictionary<FaultKind, FaultKind[]> ClaimedFirstBy = new()
    {
        [FaultKind.UnitVariant] = [FaultKind.MissingUnit],
        [FaultKind.ImplausibleValue] = [FaultKind.SentinelValue],
        [FaultKind.FloatNoise] = [FaultKind.SentinelValue, FaultKind.ImplausibleValue],
        [FaultKind.CodeSystemFallback] = [FaultKind.FreeTextCode],
        [FaultKind.TrailingWhitespace] = [FaultKind.PlaceholderText],
    };

    // A difference on a probability scale held to half the scale or more cannot fail in practice.
    private const double UninformativeThreshold = 0.5;

    private static readonly double[] CountPercentiles = [0.1, 0.25, 0.5, 0.75, 0.9];

    // Coded catalogs whose codes never repeat within a parent, so their learned weights carry the distinct-pick bias.
    private static readonly string[] DistinctPickCatalogs = ["antibiotic", "diagnosis", "homeMedication", "organism"];

    private readonly EffectiveModel _expected;
    private readonly CohortModel _model;
    private readonly JsonObject _learned;
    private readonly VerificationThresholds _thresholds;
    private readonly int _minPatientsPerCell;
    private readonly long _samplePatients;
    private readonly ExpectedPatients _patients;
    private readonly List<VerificationCheck> _checks = [];

    private ModelVerifier(EffectiveModel expected, JsonObject learned, VerificationThresholds thresholds)
    {
        _expected = expected;
        _model = expected.Model;
        _learned = learned;
        _thresholds = thresholds;
        _minPatientsPerCell = (int)Math.Max(1, Count(learned[Support]?["minPatientsPerCell"]));
        _samplePatients = Count(learned[Support]?[SectionSupport.PatientsProperty]);
        _patients = new ExpectedPatients(expected);
    }

    /// <summary>Verifies <paramref name="learned"/>, the layer learned from a sample, against <paramref name="expected"/>.</summary>
    /// <param name="expected">The model the sample should follow; its <c>support.verification</c> sets the thresholds.</param>
    /// <param name="learned">The learner's layer for the sample, as <see cref="ModelLearner.Complete"/> returns it.</param>
    /// <exception cref="ModelValidationException"><c>support.verification</c> is invalid.</exception>
    public static VerificationReport Verify(EffectiveModel expected, JsonObject learned)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(learned);
        VerificationThresholds thresholds = VerificationThresholds.Of(expected.Model);
        var verifier = new ModelVerifier(expected, learned, thresholds);
        verifier.Population();
        verifier.Timeline();
        verifier.Topology();
        verifier.Volumes();
        verifier.Chains();
        verifier.Items();
        verifier.Panels();
        verifier.Baselines();
        verifier.Messiness();
        verifier.References();
        verifier.ClosedCatalogue();
        JsonNode? support = learned[Support];
        return new VerificationReport(expected.Hash, verifier._samplePatients, Count(support?[SectionSupport.RecordsProperty]), thresholds, verifier._checks);
    }

    // Reads any JSON number, whatever CLR type a caller built the node from (GetValue converts only its own type).
    private static double? Number(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number ? value.Deserialize<double>() : null;

    private static long Count(JsonNode? node) => Number(node) is { } number ? (long)number : 0;

    private static DistributionSpec Spec(JsonNode node) =>
        node.Deserialize<DistributionSpec>(CohortJson.Options) ?? throw new InvalidDataException("A learned distribution is null.");

    private static string Path(params string[] names) => names.Aggregate(ModelPath.Root, ModelPath.Property);

    private static string Format(double value) =>
        (Math.Round(value, VerificationCheck.MeasuredDecimals, MidpointRounding.AwayFromZero) + 0.0).ToString(CultureInfo.InvariantCulture);

    // Half a unit of the item's last decimal: the most rounding moves a value.
    private static double RoundingTolerance(int decimals)
    {
        double unit = 1;
        for (int i = 0; i < decimals; i++)
        {
            unit /= 10;
        }

        return unit / 2;
    }

    private static string? Notes(params string?[] notes) => notes.Any(note => note is not null) ? string.Join("; ", notes.OfType<string>()) : null;

    private static int PositiveCount(IEnumerable<double> weights) => weights.Count(weight => weight > 0);

    // The knots of a learned table, or of a mixture's table; null for a distribution without one.
    private static int? KnotCount(DistributionSpec spec) => spec.Family switch
    {
        DistributionFactory.QuantilesFamily => spec.Knots?.Count,
        DistributionFactory.MixtureFamily => spec.Components?.Select(component => KnotCount(component.Distribution)).Max(),
        _ => null,
    };

    private static IReadOnlyDictionary<string, double> CategoricalWeights(DistributionSpec spec) =>
        spec.Weights ?? throw new ArgumentException("A categorical distribution without weights.", nameof(spec));

    // Per code of a categorical distribution, the share of patients expected to show it, from its probability.
    private static Func<string, double> ByShare(DistributionSpec spec, Func<double, double> patients)
    {
        IReadOnlyDictionary<string, double> weights = CategoricalWeights(spec);
        double total = weights.Values.Sum();
        return code => patients(weights.GetValueOrDefault(code) / total);
    }

    // The share of an item's written values that are not its most common one: the learner has a correlation or a baseline
    // only where enough patients have such a value. The most common is sought at the table's bends and between them.
    private static double Varying(ItemSpec item)
    {
        NumericCdf cdf = NumericCdf.Of(item.Values);
        double half = RoundingTolerance(item.Decimals);
        double most = cdf.Breakpoints.Concat(cdf.Breakpoints.Zip(cdf.Breakpoints.Skip(1), (low, high) => (low + high) / 2))
            .Select(point => Math.Round(point, Math.Min(item.Decimals, MaxRoundDigits), MidpointRounding.AwayFromZero))
            .Max(value => cdf.Below(value + half) - cdf.Below(value - half));
        return Math.Clamp(1 - most, 0, 1);
    }

    // The share of a kind's records left for a fault to show on by those that claim its field first.
    private double LeftFor(FaultKind fault, string kind) =>
        ClaimedFirstBy.GetValueOrDefault(fault, []).Aggregate(1.0, (left, first) => left * (1 - FaultRate(first.ToString(), kind)));

    private double FaultRate(string fault, string kind) =>
        Math.Min(1, _model.Messiness.Scale * (_model.Messiness.Faults.GetValueOrDefault(fault)?.GetValueOrDefault(kind) ?? 0));

    private static JsonObject? LearnedWeights(JsonNode? categorical) => categorical?["weights"] as JsonObject;

    // The weights a catalog's (or the panels') learned entries carry, keyed by code.
    private static JsonObject? LearnedEntryWeights(JsonNode? entries) => entries is JsonObject entryObject
        ? new JsonObject(entryObject.Select(entry => KeyValuePair.Create(entry.Key, (JsonNode?)Number(entry.Value?["weight"]))))
        : null;

    private static Dictionary<string, double> WeightsOf<T>(IReadOnlyDictionary<string, T> catalog, Func<T, double> weight) =>
        catalog.ToDictionary(entry => entry.Key, entry => weight(entry.Value), StringComparer.Ordinal);

    private void Population()
    {
        const string Section = "population";
        JsonNode? learned = _learned[Section];
        PopulationSection population = _model.Population;
        Quantiles(Section, Path(Section, "birthYear"), NumericCdf.Of(population.BirthYear), learned?["birthYear"], tolerance: 0, patients: 1);
        Quantiles(Section, Path(Section, "ageAtFirstAdmission"), NumericCdf.Of(population.AgeAtFirstAdmission), learned?["ageAtFirstAdmission"], tolerance: 0, patients: 1);
        Weights(VerificationThresholds.WeightsName, Section, Path(Section, "gender"), CategoricalWeights(population.Gender), LearnedWeights(learned?["gender"]), ByShare(population.Gender, share => share));
        Share(Section, Path(Section, "deceasedShare"), population.DeceasedShare, learned?["deceasedShare"], population.DeceasedShare, 1 - population.DeceasedShare);
    }

    private void Timeline()
    {
        const string Section = "timeline";
        JsonNode? learned = _learned[Section];
        TimelineSection timeline = _model.Timeline;
        Quantiles(Section, Path(Section, "interAdmissionGapDays"), NumericCdf.Of(timeline.InterAdmissionGapDays), learned?["interAdmissionGapDays"], tolerance: 0, _patients.WithGap());
        Quantiles(Section, Path(Section, "edToAdmissionHours"), NumericCdf.Of(timeline.EdToAdmissionHours), learned?["edToAdmissionHours"], tolerance: 0, _patients.WithEncounter(VolumeScope.EdVisit));
    }

    private void Topology()
    {
        const string Section = "topology";
        JsonNode? learned = _learned[Section];
        TopologySection topology = _model.Topology;
        Quantiles(Section, Path(Section, "staysPerPatient"), NumericCdf.Of(topology.StaysPerPatient), learned?["staysPerPatient"], tolerance: 0.5, ExpectedPatients.Thinner(_patients.WithGap(), 1));
        NumericCdf los = NumericCdf.Of(topology.LosDays);
        Quantiles(Section, Path(Section, "losDays"), los, learned?["losDays"], tolerance: 0, patients: 1);
        Quantiles(
            Section,
            Path(Section, "icuLosDays"),
            NumericCdf.Of(topology.IcuLosDays).MinimumWith(los),
            learned?["icuLosDays"],
            tolerance: 0,
            _patients.WithEncounter(VolumeScope.IcuStay),
            note: "the model's table clamped to the hospital stay, as the engine draws it");
        Share(Section, Path(Section, "edShare"), topology.EdShare, learned?["edShare"], _patients.WithEncounter(VolumeScope.EdVisit), _patients.WithoutEncounter(VolumeScope.EdVisit));
        Share(Section, Path(Section, "icuShare"), topology.IcuShare, learned?["icuShare"], _patients.WithEncounter(VolumeScope.IcuStay), _patients.WithoutEncounter(VolumeScope.IcuStay));
        if (topology.AdmitSource is { } admitSource)
        {
            Weights(VerificationThresholds.WeightsName, Section, Path(Section, "admitSource"), CategoricalWeights(admitSource), LearnedWeights(learned?["admitSource"]), ByShare(admitSource, _patients.WithAdmitSource));
        }

        if (topology.DischargeDisposition is { } disposition)
        {
            Weights(VerificationThresholds.WeightsName, Section, Path(Section, "dischargeDisposition"), CategoricalWeights(disposition), LearnedWeights(learned?["dischargeDisposition"]), ByShare(disposition, _patients.WithDisposition));
        }
    }

    private void Volumes()
    {
        const string Section = "volumes";
        const string Name = VerificationThresholds.CountsName;
        JsonNode? support = _learned[Support]?[Section];
        string[] suppressedGroups = Names(support?["suppressedGroups"]);
        string[] groupsWithoutRecords = Names(support?["groupsWithoutRecords"]);
        foreach ((string group, VolumeGroup? volume) in _model.Volumes.Groups())
        {
            string path = Path(Section, group);
            JsonNode? learned = _learned[Section]?[group];
            if (volume is null)
            {
                // A group too thin to learn still has records, which a run of the model has none of.
                if (learned is not null || suppressedGroups.Contains(group, StringComparer.Ordinal))
                {
                    _checks.Add(VerificationCheck.Failed(Name, path, _thresholds.Counts, "the model has no such group, but the sample has its events"));
                }

                continue;
            }

            VolumeGroupDefinition definition = VolumeGroupDefinition.All.Single(definition => definition.Name == group);
            if (_patients.CutKinds.Contains(definition.Kind))
            {
                _checks.Add(VerificationCheck.Skipped(Name, path, CutReason));
                continue;
            }

            if (learned?["counts"] is not JsonObject learnedCounts)
            {
                if (suppressedGroups.Contains(group, StringComparer.Ordinal))
                {
                    Absent(Name, path, Section, _thresholds.Counts, _patients.InThinnestBin(definition));
                }
                else if (groupsWithoutRecords.Contains(group, StringComparer.Ordinal) && Emits(volume))
                {
                    NoEvents(definition.Scope, path, volume);
                }
                else
                {
                    _checks.Add(VerificationCheck.Skipped(Name, path, NotObservedReason));
                }

                continue;
            }

            string? catalog = group switch
            {
                "diagnosis" or "edDiagnosis" => "diagnosis",
                "edMedicationStatement" => "homeMedication",
                _ => null,
            };
            int? cap = catalog is null ? null : DistinctCodes(catalog);
            if (catalog is not null && learnedCounts.Any(bin => IsCapUnfair(catalog, bin.Value)))
            {
                _checks.Add(VerificationCheck.Skipped(Name, path, UnknownCodesReason));
                continue;
            }

            foreach ((string bin, DistributionSpec counts) in volume.Counts)
            {
                string binPath = Path(Section, group, "counts", bin);
                if (learnedCounts[bin] is not { } learnedBin)
                {
                    _checks.Add(VerificationCheck.Skipped(Name, binPath, NotObservedReason));
                    continue;
                }

                DistributionSpec learnedSpec = Spec(learnedBin);
                (long patients, _) = Cell(Section, binPath);
                double resolution = 0.5 / ((KnotCount(learnedSpec) ?? SectionCells.KnotCount) - 1);
                if (ProbabilityAllowance(patients) + resolution >= UninformativeThreshold)
                {
                    _checks.Add(VerificationCheck.Skipped(Name, binPath, TooFewReason));
                    continue;
                }

                _checks.Add(VerificationCheck.Compare(
                    Name,
                    binPath,
                    PercentileExcess(counts, volume.Density, cap, learnedSpec, patients, resolution, binPath),
                    _thresholds.Counts,
                    string.Create(CultureInfo.InvariantCulture, $"beyond the sampling band of {patients} patients")));
            }
        }

        static string[] Names(JsonNode? names) => names is JsonArray array ? [.. array.Select(name => name?.GetValue<string>() ?? string.Empty)] : [];

        static bool Emits(VolumeGroup volume) =>
            volume.Counts.Values.Any(counts => Math.Round(NumericCdf.Of(counts).Breakpoints[^1] * volume.Density, MidpointRounding.AwayFromZero) >= 1);
    }

    // A group the model draws but the sample shows none of. A rare group (most stays send no culture) can draw none in a
    // small sample, so the absence fails only when it lies more than z standard errors below the encounters the model
    // expects to carry an event: the sum over bins of the bin's encounters times P(round(density · draw) ≥ 1). The
    // encounters per bin are the learner's count of the scope's binned encounters (support.volumes.encounters), which
    // does not depend on any group being learned, so a sample large enough fails even when every other group of the
    // scope was withheld as too thin. A sample with no binned encounter of the scope at all fails when the model gives one
    // to more than z standard errors of its patients.
    private void NoEvents(VolumeScope scope, string path, VolumeGroup volume)
    {
        const string Section = "volumes";
        const string Name = VerificationThresholds.CountsName;
        JsonNode? perBin = _learned[Support]?[Section]?[VolumeAnalyzer.EncountersProperty]?[VolumeAnalyzer.ScopeName(scope)];
        if (volume.Counts.Keys.All(bin => Count(perBin?[bin]) == 0))
        {
            double patients = _samplePatients * _patients.WithEncounter(scope);
            _checks.Add(patients == 0 ? VerificationCheck.Skipped(Name, path, NoEncounterReason)
                : patients - (_thresholds.Z * Math.Sqrt(patients * (1 - (patients / _samplePatients)))) > 0
                    ? VerificationCheck.Failed(Name, path, _thresholds.Counts, "the model draws events of the group, but the sample has none")
                    : VerificationCheck.Skipped(Name, path, TooFewReason));
            return;
        }

        long total = 0;
        double expected = 0;
        double variance = 0;
        foreach ((string bin, DistributionSpec counts) in volume.Counts)
        {
            long encounters = Count(perBin?[bin]);
            double share = 1 - NumericCdf.Of(counts).Scaled(volume.Density).Below(0.5);
            total += encounters;
            expected += encounters * share;
            variance += encounters * share * (1 - share);
        }

        if (expected - (_thresholds.Z * Math.Sqrt(variance)) > 0)
        {
            _checks.Add(VerificationCheck.Failed(
                Name,
                path,
                _thresholds.Counts,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"the model draws events of the group in about {Format(expected)} of the sample's {total} encounters, but the sample has none")));
        }
        else
        {
            _checks.Add(VerificationCheck.Skipped(Name, path, TooFewReason));
        }
    }

    // How far learned count percentiles fall outside their sampling bands, relative to the expected count. The engine
    // writes min(round(density * draw), cap), a monotone transform, so the expected p-th percentile is the table's
    // transformed the same way; the band runs from the percentile at p - δ to the one at p + δ, with δ = z standard
    // errors of a probability over the cell's patients plus the table's resolution, widened by one count for rounding.
    private double PercentileExcess(DistributionSpec expectedSpec, double density, int? cap, DistributionSpec learnedSpec, long patients, double resolution, string path)
    {
        IDistribution expected = DistributionFactory.Create(expectedSpec, path);
        IDistribution learned = DistributionFactory.Create(learnedSpec, path);
        double excess = 0;
        foreach (double p in CountPercentiles)
        {
            double delta = (_thresholds.Z * Math.Sqrt(p * (1 - p) / patients)) + resolution;
            double count = Expected(p);
            double low = Expected(Math.Max(0, p - delta)) - 1;
            double high = Expected(Math.Min(1, p + delta)) + 1;
            double value = learned.Sample(p);
            double outside = value < low ? low - value : value > high ? value - high : 0;
            excess = Math.Max(excess, outside / Math.Max(count, 1));
        }

        return excess;

        double Expected(double p)
        {
            double count = Math.Round(expected.Sample(p) * density, MidpointRounding.AwayFromZero);
            return cap is { } most ? Math.Min(count, most) : count;
        }
    }

    private void Chains()
    {
        const string Section = "chains";
        foreach (string name in ChainNames.All)
        {
            ChainSpec? spec = _model.Chains.GetValueOrDefault(name);
            JsonNode? learned = _learned[Section]?[name];
            (ResourceKind parent, ResourceKind child) = ChainAnalyzer.KindsOf(name);
            if (_patients.CutKinds.Contains(parent) || _patients.CutKinds.Contains(child))
            {
                _checks.Add(VerificationCheck.Skipped(VerificationThresholds.SharesName, Path(Section, name), CutReason));
                continue;
            }

            double expected = name == ChainNames.TestToOrganism ? ExpectedPatients.CultureGrowthShare(_model) : spec?.Share ?? 0;
            double withChild = _patients.WithChainParent(name, hit: true);
            Share(Section, Path(Section, name, "share"), expected, learned?["share"], withChild, _patients.WithChainParent(name, hit: false));
            if (spec is not null)
            {
                NumericCdf children = NumericCdf.Of(spec.Children);
                string? catalog = name switch
                {
                    ChainNames.TestToOrganism => "organism",
                    ChainNames.OrganismToSusceptibility => "antibiotic",
                    _ => null,
                };
                if (catalog is not null && IsCapUnfair(catalog, learned?["children"]))
                {
                    _checks.Add(VerificationCheck.Skipped(VerificationThresholds.QuantilesName, Path(Section, name, "children"), UnknownCodesReason));
                    continue;
                }

                if (catalog is not null)
                {
                    children = children.CappedAt(DistinctCodes(catalog));
                }
                else if (name == ChainNames.RequestToAdministration)
                {
                    children = SimulatedAdministrations.PerOrder(_expected) ?? children;
                }

                double withSeveral = _patients.WithChainParent(name, hit: true, of: 1 - children.Below(1.5));
                Quantiles(Section, Path(Section, name, "children"), children, learned?["children"], tolerance: 0.5, ExpectedPatients.Thinner(withSeveral, withChild));
            }
        }
    }

    private void Items()
    {
        const string Section = "items";
        ItemsSection items = _model.Items;
        JsonNode? learnedItems = _learned[Section];
        foreach ((string catalog, IReadOnlyDictionary<string, ItemSpec> entries, ResourceKind kind) in items.MeasuredCatalogs())
        {
            JsonObject? learned = learnedItems?[catalog] as JsonObject;
            foreach ((string code, ItemSpec item) in entries)
            {
                string path = Path(Section, catalog, code, "values");
                if (learned?[code] is null && IsNeverDrawn(catalog, code))
                {
                    _checks.Add(VerificationCheck.Skipped(VerificationThresholds.QuantilesName, path, NeverDrawnReason));
                    continue;
                }

                Quantiles(Section, path, NumericCdf.Of(item.Values), learned?[code]?["values"], RoundingTolerance(item.Decimals), _patients.WithMeasured(kind, code));
            }

            foreach ((string code, _) in learned ?? [])
            {
                if (!entries.ContainsKey(code))
                {
                    _checks.Add(VerificationCheck.Failed(VerificationThresholds.QuantilesName, Path(Section, catalog, code, "values"), _thresholds.Quantiles, "the sample has an item the model's catalog lacks"));
                }
            }
        }

        foreach ((string catalog, IReadOnlyDictionary<string, CodedItemSpec> entries) in items.CodedCatalogs())
        {
            CatalogWeights(catalog, WeightsOf(entries, entry => entry.Weight));
        }

        CatalogWeights("drug", WeightsOf(items.Drug, entry => entry.Weight));
        CatalogWeights("microTest", WeightsOf(items.MicroTest, entry => entry.Weight));
        double chainShare = _model.Chains.GetValueOrDefault(ChainNames.TestToOrganism)?.Share ?? 0;
        foreach ((string code, MicroTestSpec test) in items.MicroTest)
        {
            if (test.Weight > 0)
            {
                Share(
                    Section,
                    Path(Section, "microTest", code, "positivity"),
                    test.Positivity ?? chainShare,
                    learnedItems?["microTest"]?[code]?["positivity"],
                    _patients.WithCulture(code, grew: true),
                    _patients.WithCulture(code, grew: false));
            }
        }

        CatalogWeights("antibiotic", WeightsOf(items.Antibiotic, entry => entry.Weight));
        foreach ((string code, AntibioticSpec antibiotic) in items.Antibiotic)
        {
            if (antibiotic.Weight > 0)
            {
                // The learner withholds the whole entry with either share, so one patient share speaks for both.
                JsonNode? learned = learnedItems?["antibiotic"]?[code];
                double patients = Interpreted(code);
                Share(Section, Path(Section, "antibiotic", code, "resistant"), antibiotic.Resistant, learned?["resistant"], patients, patients);
                Share(Section, Path(Section, "antibiotic", code, "intermediate"), antibiotic.Intermediate, learned?["intermediate"], patients, patients);
            }
        }
    }

    private void CatalogWeights(string catalog, IReadOnlyDictionary<string, double> expected)
    {
        const string Section = "items";
        string path = Path(Section, catalog);
        JsonNode? learned = _learned[Section]?[catalog];
        if (catalog == "drug" && Formulary(expected, isLearned: learned is not null))
        {
            return;
        }

        string name = DistinctPickCatalogs.Contains(catalog, StringComparer.Ordinal) ? VerificationThresholds.DistinctPickWeightsName : VerificationThresholds.WeightsName;
        Weights(name, Section, path, expected, LearnedEntryWeights(learned), Patients);

        // A drug's display is written where it is given in the ICU alone, so without enough of those the learner cannot name
        // one that plenty of patients have.
        double Patients(string code) => catalog switch
        {
            "antibiotic" => Interpreted(code),
            "drug" when Count(FormularyPatients()?["drug"]?[code]) >= _minPatientsPerCell => 0,
            _ => _patients.WithCode(catalog, code),
        };
    }

    // Checks that the sample holds the model's compounds and, where its compound picks keep the drugs' weights from being
    // learned, its drugs. Returns whether that leaves no weights to check.
    private bool Formulary(IReadOnlyDictionary<string, double> drugs, bool isLearned)
    {
        const string Section = "items";
        JsonNode? patients = FormularyPatients();
        string[] compounds = Lacking(patients?["compound"], WeightsOf(_model.Items.Compound, compound => compound.Weight), _patients.WithCompound);
        if (compounds.Length > 0)
        {
            _checks.Add(VerificationCheck.Failed(VerificationThresholds.WeightsName, Path(Section, "compound"), _thresholds.Weights, LackingNote(compounds)));
        }

        if (isLearned || Count(_learned[Support]?[Section]?[CatalogAnalyzer.FormularyProperty]?[CatalogAnalyzer.CompoundPicksProperty]) == 0)
        {
            return false;
        }

        string[] missing = Lacking(patients?["drug"], drugs, code => _patients.WithCode("drug", code));
        _checks.Add(missing.Length > 0
            ? VerificationCheck.Failed(VerificationThresholds.WeightsName, Path(Section, "drug"), _thresholds.Weights, LackingNote(missing))
            : VerificationCheck.Skipped(VerificationThresholds.WeightsName, Path(Section, "drug"), "the formulary is not learned from a sample with compound picks"));
        return true;
    }

    private JsonNode? FormularyPatients() =>
        _learned[Support]?["items"]?[CatalogAnalyzer.FormularyProperty]?[SectionSupport.PatientsProperty];

    // The entries too few of the sample's patients have (counts) that the model gives to clearly more; none for a layer
    // without the counts, which only a learner for verification takes.
    private string[] Lacking(JsonNode? counts, IReadOnlyDictionary<string, double> expected, Func<string, double> patients) => counts is null
        ? []
        : [.. expected.Where(entry => entry.Value > 0 && Count(counts[entry.Key]) < _minPatientsPerCell && IsExpected(patients(entry.Key))).Select(entry => entry.Key).Order(StringComparer.Ordinal)];

    private static string LackingNote(string[] missing) =>
        $"the model draws {string.Join(", ", missing)} in more patients than the learner needs to keep them, but the sample lacks them";

    // The most codes a parent draws from a catalog whose codes never repeat within one.
    private int DistinctCodes(string catalog) => catalog == "antibiotic"
        ? PositiveCount(_model.Items.Antibiotic.Values.Select(item => item.Weight))
        : PositiveCount(_model.Items.CodedCatalogs().Single(entry => entry.Name == catalog).Catalog.Values.Select(item => item.Weight));

    // Whether the sample's parents hold more codes than the model's catalog does because the sample draws codes too thin to
    // name that the catalog lacks: a corpus whose own thin codes the learner withheld from the model.
    private bool IsCapUnfair(string catalog, JsonNode? counts)
    {
        int cap = DistinctCodes(catalog);
        long withheld = Count(_learned[Support]?["items"]?[CatalogAnalyzer.WithheldCodesProperty]?[catalog]);
        return counts is not null
            && NumericCdf.Of(Spec(counts)).Breakpoints[^1] > cap
            && withheld > 0
            && withheld + ((_learned["items"]?[catalog] as JsonObject)?.Count ?? 0) > cap;
    }

    // The share of patients an antibiotic's whole entry rests on: the thinnest of its results' outcomes.
    private double Interpreted(string code)
    {
        AntibioticSpec antibiotic = _model.Items.Antibiotic[code];
        double[] outcomes = [antibiotic.Resistant, 1 - antibiotic.Resistant, antibiotic.Intermediate, 1 - antibiotic.Intermediate];
        return outcomes.Where(share => share > 0).Min(share => _patients.WithSusceptibility(code, share));
    }

    private void Panels()
    {
        const string Section = "panels";
        if (_model.Panels.Count == 0)
        {
            return;
        }

        JsonNode? learned = _learned[Section];
        if ((string?)_learned[Support]?[Section]?["definitions"] == "corpus")
        {
            _checks.Add(VerificationCheck.Failed(
                VerificationThresholds.WeightsName,
                Path(Section),
                _thresholds.Weights,
                "the sample's panels were derived from it, not weighed over the model's; learn it with ModelLearner.ForVerification"));
            return;
        }

        // Weights are shares of the sampled draws, each choosing its panel independently.
        double total = _model.Panels.Values.Sum(panel => panel.Weight);
        Weights(
            VerificationThresholds.WeightsName, Section, Path(Section), WeightsOf(_model.Panels, panel => panel.Weight), LearnedEntryWeights(learned), _patients.WithPanel, SampledDraws);

        bool correlated = _model.Fidelity.Labs == FidelitySection.Correlated;
        foreach ((string name, PanelSpec panel) in _model.Panels)
        {
            int size = panel.Items.Count;
            if (size < 2)
            {
                continue;
            }

            string path = Path(Section, name, "correlation");
            if (learned?[name]?["correlation"] is not JsonArray matrix)
            {
                // An item is correlated in one panel only, so a panel without a matrix may go without a learned one.
                double varying = panel.Correlation is null ? 0 : panel.Items.Min(code => Varying(_model.Items.Lab[code]));
                Absent(VerificationThresholds.CorrelationName, path, Section, _thresholds.Correlation, varying * _patients.WithPanel(name), SampledDraws(name));
                continue;
            }

            if (matrix.Count != size || matrix.Any(row => row is not JsonArray cells || cells.Count != size))
            {
                _checks.Add(VerificationCheck.Failed(VerificationThresholds.CorrelationName, path, _thresholds.Correlation, "the learned matrix does not match the panel's items"));
                continue;
            }

            double distance = 0;
            for (int i = 0; i < size; i++)
            {
                for (int j = i + 1; j < size; j++)
                {
                    double expected = correlated && panel.Correlation is { } correlation ? DilutedCorrelation(panel, correlation[i][j], i, j) : 0;
                    distance = Math.Max(distance, Math.Abs((Number(matrix[i]![j]) ?? 0) - expected));
                }
            }

            // A patient's draws share its baselines, so its patients bound the trials; a correlation's standard error is at
            // most 1 / sqrt(n).
            (long patients, _) = Cell(Section, path);
            Measure(
                VerificationThresholds.CorrelationName,
                path,
                distance,
                _thresholds.Correlation + (_thresholds.Z / Math.Sqrt(patients)),
                TooFewReason,
                string.Create(CultureInfo.InvariantCulture, $"{(correlated ? "model values as the baselines dilute them" : "the labs tier draws the items independently")}; {patients} patients"));
        }

        // The learner sees the panels in the draws it sampled alone, however many patients there are.
        double SampledDraws(string name) => Count(_learned[Support]?[Section]?[PanelAnalyzer.SampledDrawsProperty]) * _model.Panels[name].Weight / total;
    }

    // The correlation of two items' normal scores the engine produces from panel correlation r: the scores mix a
    // patient baseline (share s) and an AR(1) chain (lag φ), both correlated by r. The chains' innovations are correlated at
    // the panel's draws alone, so the chains' stationary part dilutes r by sqrt(1 - φi²)·sqrt(1 - φj²) / (1 - φi·φj·c), with
    // c what the draws of other panels measuring either item, before the panel's next, leave of the chains' product.
    private double DilutedCorrelation(PanelSpec panel, double r, int i, int j)
    {
        BaselineSpec first = _model.Baselines.GetValueOrDefault(panel.Items[i]) ?? new BaselineSpec();
        BaselineSpec second = _model.Baselines.GetValueOrDefault(panel.Items[j]) ?? new BaselineSpec();
        double between = 0;
        foreach (PanelSpec other in _model.Panels.Values.Where(other => !ReferenceEquals(other, panel)))
        {
            double step = (other.Items.Contains(panel.Items[i], StringComparer.Ordinal) ? first.Lag1 : 1) * (other.Items.Contains(panel.Items[j], StringComparer.Ordinal) ? second.Lag1 : 1);
            between += other.Weight * step;
        }

        double carried = panel.Weight / (_model.Panels.Values.Sum(any => any.Weight) - between);
        double chain = Math.Sqrt(1 - (first.Lag1 * first.Lag1)) * Math.Sqrt(1 - (second.Lag1 * second.Lag1)) / (1 - (first.Lag1 * second.Lag1 * carried));
        return r * (Math.Sqrt(first.BetweenPatientShare * second.BetweenPatientShare)
            + (Math.Sqrt((1 - first.BetweenPatientShare) * (1 - second.BetweenPatientShare)) * chain));
    }

    private void Baselines()
    {
        const string Section = "baselines";
        JsonObject? learned = _learned[Section] as JsonObject;
        IReadOnlyList<(string Name, IReadOnlyDictionary<string, ItemSpec> Catalog, ResourceKind Kind)> catalogs = _model.Items.MeasuredCatalogs();
        IEnumerable<string> codes = _model.Baselines.Keys.Concat(learned?.Select(entry => entry.Key) ?? []).Distinct().Order(StringComparer.Ordinal);
        foreach (string code in codes)
        {
            // The engine applies a baseline in each catalog holding the code; the learner reads the first such catalog.
            (string? catalog, IReadOnlyDictionary<string, ItemSpec> items, ResourceKind kind) = catalogs.FirstOrDefault(entry => entry.Catalog.ContainsKey(code));
            if (catalog is null)
            {
                continue;
            }

            string path = Path(Section, code);
            if (_patients.CutKinds.Contains(kind))
            {
                // The cap drops results at random times, so consecutive ones left are further apart than the model's.
                _checks.Add(VerificationCheck.Skipped(VerificationThresholds.BaselinesName, path, CutReason));
                continue;
            }

            string tier = catalog == "lab" ? _model.Fidelity.Labs : _model.Fidelity.Charting;
            if (tier == FidelitySection.Correlated && FaultRate(nameof(FaultKind.DuplicateIdentifier), ResourceKinds.Get(kind).Name) > MaxRedrawnValues)
            {
                _checks.Add(VerificationCheck.Skipped(VerificationThresholds.BaselinesName, path, RedrawnReason));
                continue;
            }

            if (learned?[code] is not { } entry)
            {
                if (IsNeverDrawn(catalog, code))
                {
                    _checks.Add(VerificationCheck.Skipped(VerificationThresholds.BaselinesName, path, NeverDrawnReason));
                    continue;
                }

                // The learner samples this many of an item's values at most; half of it leaves room for patients with more.
                double sampled = BaselineAnalyzer.DefaultValueBudget / Math.Max(1, _patients.MeasuredPerPatient(kind, code)) / 2;
                Absent(VerificationThresholds.BaselinesName, path, Section, _thresholds.Baselines, Varying(items[code]) * _patients.WithBaseline(kind, code), sampled);
                continue;
            }

            (long patients, _) = Cell(Section, path);
            JsonNode? errors = _learned[Support]?[Section]?[BaselineAnalyzer.ErrorsProperty]?[code];
            BaselineSpec spec = _model.Baselines.GetValueOrDefault(code) ?? new BaselineSpec();
            double expectedShare = tier == FidelitySection.Independent ? 0 : spec.BetweenPatientShare;
            double expectedLag = tier == FidelitySection.Correlated ? spec.Lag1 : 0;

            Compare(BaselineAnalyzer.ShareProperty, expectedShare);
            Compare(BaselineAnalyzer.Lag1Property, expectedLag);

            // Both rest on the item's sampled patients, and lag-1, by which the share is read, on their within-stay pairs too:
            // sparse stays hold few, and the learner's error says what they are worth. Lag-1's is a whole standard error, so
            // the larger of the two counts; the share's is what lag-1 adds to its own.
            void Compare(string parameter, double expected)
            {
                double sampling = 0.5 / Math.Sqrt(patients);
                double pairs = Number(errors?[parameter]) ?? double.PositiveInfinity;
                double error = parameter == BaselineAnalyzer.Lag1Property ? Math.Max(sampling, pairs) : Math.Sqrt((sampling * sampling) + (pairs * pairs));
                double learnedValue = Number(entry[parameter]) ?? 0;
                Measure(
                    VerificationThresholds.BaselinesName,
                    Path(Section, code, parameter),
                    Math.Abs(learnedValue - expected),
                    _thresholds.Baselines + (_thresholds.Z * error),
                    NotIdentifiableReason,
                    string.Create(CultureInfo.InvariantCulture, $"learned {Format(learnedValue)}; model {Format(expected)} at the {tier} tier; {patients} patients"));
            }
        }
    }

    // Every catalogued fault on every kind it applies to, against min(1, scale · rate) (0 where the model does not rate
    // it), with a binomial allowance over the trials the learner recorded; then every unclassified oddity, a warning.
    private void Messiness()
    {
        const string Section = "messiness";
        const string Name = VerificationThresholds.FaultRatesName;
        JsonNode? learned = _learned[Section]?["faults"];
        foreach (FaultEntry fault in FaultCatalogue.All)
        {
            foreach (ResourceKind kind in fault.AppliesTo)
            {
                string kindName = ResourceKinds.Get(kind).Name;
                string path = Path(Section, "faults", fault.Name, kindName);

                // A model without discharge dispositions leaves the link out of every encounter.
                double expected = fault.Kind == FaultKind.DroppedOptionalLink && _model.Topology.DischargeDisposition is null ? 1 : FaultRate(fault.Name, kindName);
                if (Number(learned?[fault.Name]?[kindName]) is not { } learnedRate)
                {
                    // An implausible reading shows only where an item has several, which patients alone do not tell.
                    double showable = ShowableFaults * LeftFor(fault.Kind, kindName);
                    double patients = fault.Kind == FaultKind.ImplausibleValue
                        ? 0
                        : ExpectedPatients.Thinner(_patients.WithRecord(kind, expected * showable), _patients.WithRecord(kind, (1 - expected) * showable));
                    Absent(Name, path, Section, _thresholds.FaultRates, patients);
                    continue;
                }

                (_, long trials) = Cell(Section, path);
                double allowance = _thresholds.Z * Math.Sqrt(Math.Max(expected * (1 - expected), 1.0 / trials) / trials);
                Measure(
                    Name,
                    path,
                    Math.Abs(learnedRate - expected),
                    _thresholds.FaultRates + allowance,
                    TooFewReason,
                    string.Create(CultureInfo.InvariantCulture, $"learned {Format(learnedRate)} over {trials} trials; model {Format(expected)}"));
            }
        }

        if (_learned[Support]?[Section]?["unclassified"] is not JsonObject unclassified)
        {
            return;
        }

        string root = Path(Support, Section, "unclassified");
        (string Path, long Count)[] found = [.. unclassified.Select(entry => (entry.Key, Count(entry.Value))).Where(entry => entry.Item2 > 0)];
        if (found.Length == 0)
        {
            _checks.Add(VerificationCheck.Compare(VerificationThresholds.UnclassifiedFaultsName, root, 0, 0, "every fault found is catalogued"));
            return;
        }

        foreach ((string path, long count) in found)
        {
            _checks.Add(VerificationCheck.Warned(
                VerificationThresholds.UnclassifiedFaultsName,
                ModelPath.Property(root, path),
                count,
                "records messy in a way no catalogued fault explains; never learned as a fault"));
        }
    }

    private void References()
    {
        if (_learned[Support]?["references"] is not JsonObject paths)
        {
            return;
        }

        foreach ((string path, JsonNode? counts) in paths)
        {
            long total = Count(counts?["total"]);
            long resolved = Count(counts?["resolved"]);
            if (total > 0)
            {
                _checks.Add(VerificationCheck.Compare(
                    VerificationThresholds.UnresolvedReferencesName,
                    path,
                    total - resolved,
                    _thresholds.UnresolvedReferences,
                    string.Create(CultureInfo.InvariantCulture, $"{resolved} of {total} references resolve")));
            }
        }
    }

    private void ClosedCatalogue()
    {
        long unresolved = Count(_learned[Support]?["unresolvedRecords"]);
        string note = unresolved == 0
            ? "every record is of a catalogued kind"
            : "records of no catalogued kind, by resource type: " + string.Join(
                ", ",
                (_learned[Support]?["unresolvedRecordsByResourceType"] as JsonObject ?? []).Select(entry => string.Create(CultureInfo.InvariantCulture, $"{entry.Key} {Count(entry.Value)}")));
        _checks.Add(VerificationCheck.Compare(VerificationThresholds.UnclassifiedRecordsName, Path(Support, "unresolvedRecords"), unresolved, _thresholds.UnclassifiedRecords, note));
    }

    // A learned table's KS distance from the expected one, held to the floor plus z standard errors of a probability over
    // the cell's patients plus half a knot interval of the table's resolution. patients is the share of patients the model
    // gives a value.
    private void Quantiles(string section, string path, NumericCdf expected, JsonNode? learned, double tolerance, double patients, string? note = null)
    {
        const string Name = VerificationThresholds.QuantilesName;
        if (learned is null)
        {
            Absent(Name, path, section, _thresholds.Quantiles, patients);
            return;
        }

        DistributionSpec spec = Spec(learned);
        (long learnedPatients, _) = Cell(section, path);
        double resolution = KnotCount(spec) is { } knots ? 0.5 / (knots - 1) : 0;
        Measure(
            Name,
            path,
            NumericCdf.KolmogorovSmirnov(expected, NumericCdf.Of(spec), tolerance),
            _thresholds.Quantiles + ProbabilityAllowance(learnedPatients) + resolution,
            TooFewReason,
            Notes(note, string.Create(CultureInfo.InvariantCulture, $"{learnedPatients} patients")));
    }

    // z standard errors of a probability (at its widest, 0.5) estimated from n patients.
    private double ProbabilityAllowance(long patients) => _thresholds.Z * 0.5 / Math.Sqrt(patients);

    // withHit and withMiss are the shares of patients the model gives a trial with and without a hit.
    private void Share(string section, string path, double expected, JsonNode? learned, double withHit, double withMiss)
    {
        const string Name = VerificationThresholds.SharesName;
        if (Number(learned) is not { } share)
        {
            Absent(Name, path, section, _thresholds.Shares, ExpectedPatients.Thinner(withHit, withMiss));
            return;
        }

        // Shares are drawn per trial; a share of 0 or 1 has no spread of its own, so one trial's worth keeps a stray hit
        // measurable.
        (_, long trials) = Cell(section, path);
        double allowance = _thresholds.Z * Math.Sqrt(Math.Max(expected * (1 - expected), 1.0 / trials) / trials);
        Measure(
            Name,
            path,
            Math.Abs(share - expected),
            _thresholds.Shares + allowance,
            TooFewReason,
            string.Create(CultureInfo.InvariantCulture, $"learned {Format(share)} over {trials} trials; model {Format(expected)}"));
    }

    // Compares normalized weights code by code. A code the layer lacks or weights 0 fails the check when the model gives it
    // to enough patients (patients, the share of them; at most the count most gives) that the learner would have kept it.
    // Any other such code is a suppressed cell when the section suppressed any, so both sides are renormalized over the
    // other codes; otherwise it is a code the sample never drew.
    // The floor widens by z standard errors of a share over the cell's picks.
    private void Weights(
        string name,
        string section,
        string path,
        IReadOnlyDictionary<string, double> expected,
        JsonObject? learned,
        Func<string, double> patients,
        Func<string, double>? most = null)
    {
        double floor = name == VerificationThresholds.DistinctPickWeightsName ? _thresholds.DistinctPickWeights : _thresholds.Weights;
        string[] missing =
        [
            .. expected.Where(entry => entry.Value > 0 && !(Number(learned?[entry.Key]) > 0) && IsExpected(patients(entry.Key), most?.Invoke(entry.Key) ?? double.PositiveInfinity))
                .Select(entry => entry.Key)
                .Order(StringComparer.Ordinal),
        ];
        learned ??= [];
        bool suppressed = SuppressedIn(section);
        string[] codes = [.. expected.Keys.Concat(learned.Select(entry => entry.Key)).Distinct().Order(StringComparer.Ordinal)];
        string[] kept = [.. codes.Where(code => !suppressed || Number(learned[code]) > 0)];
        double expectedTotal = kept.Sum(code => expected.GetValueOrDefault(code));
        double learnedTotal = kept.Sum(code => Number(learned[code]) ?? 0);

        // Before the sampling tolerance and the one-code skip: a sample whose positive-weight codes share none with the
        // model's can come from no run of it, however few picks it rests on, suppressed cells or not.
        bool overlaps = codes.Any(code => (Number(learned[code]) ?? 0) > 0 && expected.GetValueOrDefault(code) > 0);
        if (learnedTotal > 0 && !overlaps)
        {
            _checks.Add(VerificationCheck.Failed(name, path, floor, "the sample draws only codes the model does not weight"));
            return;
        }

        if (missing.Length > 0)
        {
            _checks.Add(VerificationCheck.Failed(name, path, floor, LackingNote(missing)));
            return;
        }

        if (kept.Length < 2 || learnedTotal <= 0)
        {
            // One code left says nothing about relative weights.
            Skip(name, path, section);
            return;
        }

        double distance = kept.Max(code => Math.Abs((expected.GetValueOrDefault(code) / expectedTotal) - ((Number(learned[code]) ?? 0) / learnedTotal)));
        (_, long picks) = Cell(section, path);
        int left = codes.Length - kept.Length;
        Measure(
            name,
            path,
            distance,
            floor + (_thresholds.Z * 0.5 / Math.Sqrt(picks)),
            TooFewReason,
            Notes(
                string.Create(CultureInfo.InvariantCulture, $"{picks} picks"),
                left > 0 ? string.Create(CultureInfo.InvariantCulture, $"{left} codes left out as suppressed") : null));
    }

    // A probability-scale check, skipped as uninformative when its threshold reaches half the scale.
    private void Measure(string name, string path, double measured, double threshold, string uninformativeReason, string? note)
    {
        _checks.Add(threshold >= UninformativeThreshold
            ? VerificationCheck.Skipped(name, path, uninformativeReason)
            : VerificationCheck.Compare(name, path, measured, threshold, note));
    }

    // The distinct patients and records the learner recorded for the cell at path; a cell without a record (a layer from
    // an older learner) is taken to rest on minPatientsPerCell of each, the least a written cell rests on.
    private (long Patients, long Records) Cell(string section, string path)
    {
        JsonNode? cell = _learned[Support]?[section]?[CellSupport.Property]?[path];
        long patients = Count(cell?[CellSupport.PatientsProperty]);
        long records = Count(cell?[CellSupport.RecordsProperty]);
        return (Math.Max(patients, _minPatientsPerCell), Math.Max(records, _minPatientsPerCell));
    }

    // Whether the sample holds enough patients that a cell the model shows in this share of them, and the learner reads from
    // at most this many, would be written: more than z standard errors above minPatientsPerCell.
    private bool IsExpected(double share, double most = double.PositiveInfinity)
    {
        double expected = Math.Min(_samplePatients * share, most);
        double variance = expected < most ? expected * (1 - share) : expected;
        return expected - (_thresholds.Z * Math.Sqrt(variance)) >= _minPatientsPerCell;
    }

    // A cell the layer lacks, which the model shows in this share of patients: a failure where that is enough to learn it.
    private void Absent(string name, string path, string section, double threshold, double share, double most = double.PositiveInfinity)
    {
        if (!IsExpected(share, most))
        {
            Skip(name, path, section);
            return;
        }

        _checks.Add(VerificationCheck.Failed(
            name,
            path,
            threshold,
            string.Create(
                CultureInfo.InvariantCulture,
                $"the model shows it in about {Math.Round(_samplePatients * share)} of the sample's {_samplePatients} patients, but the sample has fewer than the {_minPatientsPerCell} it is learned from")));
    }

    private void Skip(string name, string path, string section) =>
        _checks.Add(VerificationCheck.Skipped(name, path, SuppressedIn(section) ? SuppressedReason : NotObservedReason));

    // A lab item no panel lists: draws run panels, so the engine never writes it, and its absence from a sample is
    // expected rather than a suppressed or unobserved cell.
    private bool IsNeverDrawn(string catalog, string code) =>
        catalog == "lab" && !_model.Panels.Values.Any(panel => panel.Items.Contains(code, StringComparer.Ordinal));

    private bool SuppressedIn(string section) => Count(_learned[Support]?[section]?[SectionSupport.SuppressedCellsProperty]) > 0;
}
