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

namespace Ignixa.FhirFakes.Cohort.Verification;

/// <summary>
/// Diffs a layer learned from a sample (<see cref="ModelLearner.Complete"/>) against the model the sample is meant to
/// follow, section by section, and returns every check (<see cref="VerificationReport"/>). Pure: no I/O, and the same
/// inputs give the same report.
/// </summary>
/// <remarks>
/// <para>The learned input is the learner's raw layer, not a model merged from it: a merged model would fill every cell
/// the learner suppressed or never saw with a base value, and a suppressed cell would pass as a perfect match. Here a
/// cell absent from the layer is skipped (<c>skipped: suppressed</c> when its section suppressed any cell, else
/// <c>skipped: not observed in the sample</c>; a lab item in no panel, which the engine never draws, and its baseline are
/// <c>skipped: in no panel, so the engine never draws it</c>), never failed. The layer must be learned for the expected
/// model's panels with <c>ModelLearner.ForVerification(kinds, options, expected.Model)</c>, which weighs the sample over
/// them and never derives panels of its own; a layer whose panels were derived (<c>support.panels.definitions</c>
/// <c>corpus</c>) fails the panel check rather than comparing different panels that share a name.</para>
/// <para>Each comparison is against what the engine writes under the model, not the raw table: values rounded to the
/// item's decimals or to whole counts (a tolerance of half a unit, <see cref="NumericCdf.KolmogorovSmirnov"/>), counts
/// scaled by their density and capped at the catalog size where codes are distinct, administrations as many as an order's
/// frequency gives before the discharge (<see cref="SimulatedAdministrations"/>), ICU stays clamped to their hospital
/// stay, a culture's growth driven by its test's positivity, and correlations and baselines as the fidelity tier applies
/// them (none under <c>independent</c>, shares only under <c>baseline</c>, and under <c>correlated</c> a panel's
/// correlation as the baselines and the AR(1) chains dilute it).</para>
/// <para>A check's threshold is its kind's floor (<see cref="VerificationThresholds"/>) plus <c>z</c> standard errors of
/// sampling over the exact counts the learner records for the cell (<see cref="CellSupport"/>,
/// <c>support.&lt;section&gt;.cells</c>): patients for tables, correlations and baselines, whose values cluster by patient;
/// records (trials, picks) for shares and weights, which are drawn independently. The allowance shrinks as 1/√n, so the
/// same thresholds hold a small sample loosely and a large one tightly. A cell without recorded counts (a layer from an
/// older learner) is taken to rest on <c>minPatientsPerCell</c>, the least a written cell rests on. When the allowance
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
    private const string Support = SectionSupport.SupportProperty;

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
    private readonly List<VerificationCheck> _checks = [];

    private ModelVerifier(EffectiveModel expected, JsonObject learned, VerificationThresholds thresholds)
    {
        _expected = expected;
        _model = expected.Model;
        _learned = learned;
        _thresholds = thresholds;
        _minPatientsPerCell = (int)Math.Max(1, Count(learned[Support]?["minPatientsPerCell"]));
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
        return new VerificationReport(expected.Hash, Count(support?[SectionSupport.PatientsProperty]), Count(support?[SectionSupport.RecordsProperty]), thresholds, verifier._checks);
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
        Quantiles(Section, Path(Section, "birthYear"), NumericCdf.Of(population.BirthYear), learned?["birthYear"], tolerance: 0);
        Quantiles(Section, Path(Section, "ageAtFirstAdmission"), NumericCdf.Of(population.AgeAtFirstAdmission), learned?["ageAtFirstAdmission"], tolerance: 0);
        Weights(VerificationThresholds.WeightsName, Section, Path(Section, "gender"), CategoricalWeights(population.Gender), LearnedWeights(learned?["gender"]));
        Share(Section, Path(Section, "deceasedShare"), population.DeceasedShare, learned?["deceasedShare"]);
    }

    private void Timeline()
    {
        const string Section = "timeline";
        JsonNode? learned = _learned[Section];
        TimelineSection timeline = _model.Timeline;
        Quantiles(Section, Path(Section, "interAdmissionGapDays"), NumericCdf.Of(timeline.InterAdmissionGapDays), learned?["interAdmissionGapDays"], tolerance: 0);
        Quantiles(Section, Path(Section, "edToAdmissionHours"), NumericCdf.Of(timeline.EdToAdmissionHours), learned?["edToAdmissionHours"], tolerance: 0);
    }

    private void Topology()
    {
        const string Section = "topology";
        JsonNode? learned = _learned[Section];
        TopologySection topology = _model.Topology;
        Quantiles(Section, Path(Section, "staysPerPatient"), NumericCdf.Of(topology.StaysPerPatient), learned?["staysPerPatient"], tolerance: 0.5);
        NumericCdf los = NumericCdf.Of(topology.LosDays);
        Quantiles(Section, Path(Section, "losDays"), los, learned?["losDays"], tolerance: 0);
        Quantiles(
            Section,
            Path(Section, "icuLosDays"),
            NumericCdf.Of(topology.IcuLosDays).MinimumWith(los),
            learned?["icuLosDays"],
            tolerance: 0,
            note: "the model's table clamped to the hospital stay, as the engine draws it");
        Share(Section, Path(Section, "edShare"), topology.EdShare, learned?["edShare"]);
        Share(Section, Path(Section, "icuShare"), topology.IcuShare, learned?["icuShare"]);
        if (topology.AdmitSource is { } admitSource)
        {
            Weights(VerificationThresholds.WeightsName, Section, Path(Section, "admitSource"), CategoricalWeights(admitSource), LearnedWeights(learned?["admitSource"]));
        }

        if (topology.DischargeDisposition is { } disposition)
        {
            Weights(VerificationThresholds.WeightsName, Section, Path(Section, "dischargeDisposition"), CategoricalWeights(disposition), LearnedWeights(learned?["dischargeDisposition"]));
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
                if (learned is not null)
                {
                    _checks.Add(VerificationCheck.Failed(Name, path, _thresholds.Counts, "the model has no such group, but the sample has its events"));
                }

                continue;
            }

            if (learned?["counts"] is not JsonObject learnedCounts)
            {
                if (suppressedGroups.Contains(group, StringComparer.Ordinal))
                {
                    _checks.Add(VerificationCheck.Skipped(Name, path, SuppressedReason));
                }
                else if (groupsWithoutRecords.Contains(group, StringComparer.Ordinal) && Emits(volume))
                {
                    NoEvents(group, path, volume);
                }
                else
                {
                    _checks.Add(VerificationCheck.Skipped(Name, path, NotObservedReason));
                }

                continue;
            }

            int? cap = group switch
            {
                "diagnosis" or "edDiagnosis" => PositiveCount(_model.Items.Diagnosis.Values.Select(item => item.Weight)),
                "edMedicationStatement" => PositiveCount(_model.Items.HomeMedication.Values.Select(item => item.Weight)),
                _ => null,
            };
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
    // scope was withheld as too thin. A sample with no binned encounter of the scope at all fails outright.
    private void NoEvents(string group, string path, VolumeGroup volume)
    {
        const string Section = "volumes";
        const string Name = VerificationThresholds.CountsName;
        VolumeScope scope = VolumeGroupDefinition.All.Single(definition => definition.Name == group).Scope;
        JsonNode? perBin = _learned[Support]?[Section]?[VolumeAnalyzer.EncountersProperty]?[VolumeAnalyzer.ScopeName(scope)];
        if (volume.Counts.Keys.All(bin => Count(perBin?[bin]) == 0))
        {
            _checks.Add(VerificationCheck.Failed(Name, path, _thresholds.Counts, "the model draws events of the group, but the sample has none"));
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
            double expected = name == ChainNames.TestToOrganism ? CultureGrowthShare(spec) : spec?.Share ?? 0;
            Share(Section, Path(Section, name, "share"), expected, learned?["share"]);
            if (spec is not null)
            {
                NumericCdf children = NumericCdf.Of(spec.Children);
                int? cap = name switch
                {
                    ChainNames.TestToOrganism => PositiveCount(_model.Items.Organism.Values.Select(item => item.Weight)),
                    ChainNames.OrganismToSusceptibility => PositiveCount(_model.Items.Antibiotic.Values.Select(item => item.Weight)),
                    _ => null,
                };
                if (cap is { } count)
                {
                    children = children.CappedAt(count);
                }
                else if (name == ChainNames.RequestToAdministration && learned?["children"] is not null)
                {
                    children = SimulatedAdministrations.PerOrder(_expected) ?? children;
                }

                Quantiles(Section, Path(Section, name, "children"), children, learned?["children"], tolerance: 0.5);
            }
        }
    }

    // The share of cultures that grow: each test's positivity, or the chain share where it has none, by test weight.
    private double CultureGrowthShare(ChainSpec? chain)
    {
        double chainShare = chain?.Share ?? 0;
        MicroTestSpec[] tests = [.. _model.Items.MicroTest.Values.Where(test => test.Weight > 0)];
        double total = tests.Sum(test => test.Weight);
        return total > 0 ? tests.Sum(test => test.Weight * (test.Positivity ?? chainShare)) / total : chainShare;
    }

    private void Items()
    {
        const string Section = "items";
        ItemsSection items = _model.Items;
        JsonNode? learnedItems = _learned[Section];
        foreach ((string catalog, IReadOnlyDictionary<string, ItemSpec> entries, _) in items.MeasuredCatalogs())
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

                Quantiles(Section, path, NumericCdf.Of(item.Values), learned?[code]?["values"], RoundingTolerance(item.Decimals));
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
                Share(Section, Path(Section, "microTest", code, "positivity"), test.Positivity ?? chainShare, learnedItems?["microTest"]?[code]?["positivity"]);
            }
        }

        CatalogWeights("antibiotic", WeightsOf(items.Antibiotic, entry => entry.Weight));
        foreach ((string code, AntibioticSpec antibiotic) in items.Antibiotic)
        {
            if (antibiotic.Weight > 0)
            {
                JsonNode? learned = learnedItems?["antibiotic"]?[code];
                Share(Section, Path(Section, "antibiotic", code, "resistant"), antibiotic.Resistant, learned?["resistant"]);
                Share(Section, Path(Section, "antibiotic", code, "intermediate"), antibiotic.Intermediate, learned?["intermediate"]);
            }
        }
    }

    private void CatalogWeights(string catalog, IReadOnlyDictionary<string, double> expected)
    {
        const string Section = "items";
        string path = Path(Section, catalog);
        JsonNode? learned = _learned[Section]?[catalog];
        if (learned is null && catalog == "drug" && _learned[Support]?[Section]?["formulary"]?["learned"] is JsonValue formulary && !formulary.GetValue<bool>())
        {
            _checks.Add(VerificationCheck.Skipped(VerificationThresholds.WeightsName, path, "the formulary is not learned from a sample with compound picks"));
            return;
        }

        string name = DistinctPickCatalogs.Contains(catalog, StringComparer.Ordinal) ? VerificationThresholds.DistinctPickWeightsName : VerificationThresholds.WeightsName;
        Weights(name, Section, path, expected, LearnedEntryWeights(learned));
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
        Weights(VerificationThresholds.WeightsName, Section, Path(Section), WeightsOf(_model.Panels, panel => panel.Weight), LearnedEntryWeights(learned));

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
                Skip(VerificationThresholds.CorrelationName, path, Section);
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
    }

    // The correlation of two items' normal scores the engine produces from panel correlation r: the scores mix a
    // patient baseline (share s) and an AR(1) chain (lag φ), both correlated by r, so the chain's stationary part dilutes
    // it by sqrt(1 - φi²)·sqrt(1 - φj²) / (1 - φi·φj) when the two lags differ.
    private double DilutedCorrelation(PanelSpec panel, double r, int i, int j)
    {
        BaselineSpec first = _model.Baselines.GetValueOrDefault(panel.Items[i]) ?? new BaselineSpec();
        BaselineSpec second = _model.Baselines.GetValueOrDefault(panel.Items[j]) ?? new BaselineSpec();
        double chain = Math.Sqrt(1 - (first.Lag1 * first.Lag1)) * Math.Sqrt(1 - (second.Lag1 * second.Lag1)) / (1 - (first.Lag1 * second.Lag1));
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
            string? catalog = catalogs.FirstOrDefault(entry => entry.Catalog.ContainsKey(code)).Name;
            if (catalog is null)
            {
                continue;
            }

            string path = Path(Section, code);
            if (learned?[code] is not { } entry)
            {
                if (IsNeverDrawn(catalog, code))
                {
                    _checks.Add(VerificationCheck.Skipped(VerificationThresholds.BaselinesName, path, NeverDrawnReason));
                    continue;
                }

                Skip(VerificationThresholds.BaselinesName, path, Section);
                continue;
            }

            // The estimate rests on the item's sampled patients.
            (long patients, _) = Cell(Section, path);
            double allowance = _thresholds.Z * 0.5 / Math.Sqrt(patients);
            string tier = catalog == "lab" ? _model.Fidelity.Labs : _model.Fidelity.Charting;
            BaselineSpec spec = _model.Baselines.GetValueOrDefault(code) ?? new BaselineSpec();
            double expectedShare = tier == FidelitySection.Independent ? 0 : spec.BetweenPatientShare;
            double expectedLag = tier == FidelitySection.Correlated ? spec.Lag1 : 0;

            // Lag-1 is learned from within-patient demeaned pairs, which remove the baseline, so its error does not grow
            // with the share and both parameters take the same allowance.
            Compare("betweenPatientShare", expectedShare);
            Compare("lag1", expectedLag);

            void Compare(string parameter, double expected)
            {
                double learnedValue = Number(entry[parameter]) ?? 0;
                Measure(
                    VerificationThresholds.BaselinesName,
                    Path(Section, code, parameter),
                    Math.Abs(learnedValue - expected),
                    _thresholds.Baselines + allowance,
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
                double rate = _model.Messiness.Faults.GetValueOrDefault(fault.Name)?.GetValueOrDefault(kindName) ?? 0;
                double expected = Math.Min(1, _model.Messiness.Scale * rate);
                if (Number(learned?[fault.Name]?[kindName]) is not { } learnedRate)
                {
                    Skip(Name, path, Section);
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
    // the cell's patients plus half a knot interval of the table's resolution.
    private void Quantiles(string section, string path, NumericCdf expected, JsonNode? learned, double tolerance, string? note = null)
    {
        const string Name = VerificationThresholds.QuantilesName;
        if (learned is null)
        {
            Skip(Name, path, section);
            return;
        }

        DistributionSpec spec = Spec(learned);
        (long patients, _) = Cell(section, path);
        double resolution = KnotCount(spec) is { } knots ? 0.5 / (knots - 1) : 0;
        Measure(
            Name,
            path,
            NumericCdf.KolmogorovSmirnov(expected, NumericCdf.Of(spec), tolerance),
            _thresholds.Quantiles + ProbabilityAllowance(patients) + resolution,
            TooFewReason,
            Notes(note, string.Create(CultureInfo.InvariantCulture, $"{patients} patients")));
    }

    // z standard errors of a probability (at its widest, 0.5) estimated from n patients.
    private double ProbabilityAllowance(long patients) => _thresholds.Z * 0.5 / Math.Sqrt(patients);

    private void Share(string section, string path, double expected, JsonNode? learned)
    {
        const string Name = VerificationThresholds.SharesName;
        if (Number(learned) is not { } share)
        {
            Skip(Name, path, section);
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

    // Compares normalized weights code by code. A code the layer lacks or weights 0 is a suppressed cell when the section
    // suppressed any, so both sides are renormalized over the other codes; otherwise it is a code the sample never drew.
    // The floor widens by z standard errors of a share over the cell's picks.
    private void Weights(string name, string section, string path, IReadOnlyDictionary<string, double> expected, JsonObject? learned)
    {
        double floor = name == VerificationThresholds.DistinctPickWeightsName ? _thresholds.DistinctPickWeights : _thresholds.Weights;
        if (learned is null)
        {
            Skip(name, path, section);
            return;
        }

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

    private void Skip(string name, string path, string section) =>
        _checks.Add(VerificationCheck.Skipped(name, path, SuppressedIn(section) ? SuppressedReason : NotObservedReason));

    // A lab item no panel lists: draws run panels, so the engine never writes it, and its absence from a sample is
    // expected rather than a suppressed or unobserved cell.
    private bool IsNeverDrawn(string catalog, string code) =>
        catalog == "lab" && !_model.Panels.Values.Any(panel => panel.Items.Contains(code, StringComparer.Ordinal));

    private bool SuppressedIn(string section) => Count(_learned[Support]?[section]?[SectionSupport.SuppressedCellsProperty]) > 0;
}
