// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

/// <summary>
/// The fidelity tiers of labs and charting: <c>independent</c> draws every value on its own, <c>baseline</c> adds a
/// per-patient random effect, <c>correlated</c> adds a Gaussian copula across a panel and AR(1) within a stay. Every tier
/// keeps each item's marginal distribution, and a tier changes only its own provider's value bytes.
/// </summary>
public class FidelityTierTests
{
    private const ulong Seed = 42;
    private const int StatisticsPatients = 3000;
    private const int BytePatients = 40;

    private const string Hemoglobin = "718-7";
    private const string Hematocrit = "4544-3";
    private const string Sodium = "2951-2";
    private const string HeartRate = "8867-4";
    private const string RespiratoryRate = "9279-1";

    private const double ConfiguredLag1 = 0.7;

    // Only labs and charting generate. Every lab draw runs blood-count, whose hemoglobin (718-7) and hematocrit (4544-3)
    // correlate 0.9 with lag1 0.7 and no baseline, and whose sodium (2951-2) has a baseline share of 0.5 and no lag. The
    // ICU heart rate (8867-4) has lag1 0.7, the ICU respiratory rate (9279-1) a baseline share of 0.5. Every stay has an
    // ICU segment at a low chart density, so chart values spread over many patients: within-patient clustering shrinks
    // the effective sample, and the marginal comparison needs it large.
    private const string StatisticsPatch = """
        {"volumes":{"diagnosis":null,"edDiagnosis":null,"procedure":null,"edProcedure":null,"procedureEvent":null,
                    "medication":null,"edMedication":null,"edMedicationStatement":null,"icuMedication":null,"microbiology":null,
                    "output":null,"datetimeEvent":null,"edTriage":null,"edVitalSigns":null,
                    "lab":{"density":0.5},"chart":{"density":0.1}},
         "topology":{"icuShare":1},
         "panels":{"blood-count":{"items":["718-7","4544-3","2951-2"],"correlation":[[1,0.9,0],[0.9,1,0],[0,0,1]]},
                   "basic-metabolic":{"weight":0,"correlation":null},"lactate":{"weight":0}},
         "baselines":{"718-7":{"betweenPatientShare":0,"lag1":0.7},
                      "4544-3":{"betweenPatientShare":0,"lag1":0.7},
                      "2951-2":{"betweenPatientShare":0.5,"lag1":0},
                      "8867-4":{"betweenPatientShare":0,"lag1":0.7},
                      "9279-1":{"betweenPatientShare":0.5,"lag1":0}}}
        """;

    private static readonly ResourceKind[] ChartingValueKinds =
    [
        ResourceKind.EdObservation, ResourceKind.EdVitalSignsObservation, ResourceKind.IcuChartObservation, ResourceKind.IcuOutputObservation,
    ];

    private static readonly Dictionary<string, Lazy<Measurements>> StatisticsRuns = new(StringComparer.Ordinal)
    {
        ["independent"] = new(() => Measurements.Of(StatisticsModel("independent"))),
        ["baseline"] = new(() => Measurements.Of(StatisticsModel("baseline"))),
        ["correlated"] = new(() => Measurements.Of(StatisticsModel("correlated"))),
    };

    private static readonly InMemoryResourceWriter GoldenRun = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, BytePatients);

    // Byte-comparison runs over the golden model with one provider's tier changed, keyed by provider:tier.
    private static readonly Dictionary<string, InMemoryResourceWriter> TierRuns = new(StringComparer.Ordinal);

    public static TheoryData<string> CorrelatingTiers() => ["baseline", "correlated"];

    public static TheoryData<string, ResourceKind> NonLabObservationKinds() =>
        Cross(EngineRuns.PatientKinds.Except([ResourceKind.LabObservation]));

    public static TheoryData<string, ResourceKind> NonChartingValueKinds() =>
        Cross(EngineRuns.PatientKinds.Except(ChartingValueKinds));

    public static TheoryData<string, string> MarginalCases()
    {
        TheoryData<string, string> cases = [];
        foreach (string tier in (string[])["baseline", "correlated"])
        {
            foreach (string item in (string[])[Hemoglobin, Hematocrit, Sodium, $"chart:{HeartRate}", $"chart:{RespiratoryRate}"])
            {
                cases.Add(tier, item);
            }
        }

        return cases;
    }

    [Theory]
    [InlineData(Hemoglobin)]
    [InlineData($"chart:{HeartRate}")]
    public void GivenIndependentTier_WhenValuesSortedByEffectiveTimeWithinAStay_ThenLag1AutocorrelationIsNearZero(string item)
    {
        // Act
        List<(double, double)> pairs = StatisticsRuns["independent"].Value.Lag1Pairs(item);

        // Assert
        pairs.Count.ShouldBeGreaterThanOrEqualTo(5000);
        Math.Abs(SampleStatistics.Spearman(pairs)).ShouldBeLessThanOrEqualTo(0.05);
    }

    [Theory]
    [InlineData(Sodium)]
    [InlineData($"chart:{RespiratoryRate}")]
    public void GivenBaselineTier_WhenGenerated_ThenBetweenPatientShareIsAtLeastPoint3(string item)
    {
        // Act
        List<(double, double)> pairs = StatisticsRuns["baseline"].Value.SamePatientPairs(item);

        // Assert
        pairs.Count.ShouldBeGreaterThanOrEqualTo(500);
        SampleStatistics.Spearman(pairs).ShouldBeGreaterThanOrEqualTo(0.3);
    }

    [Theory]
    [InlineData(Sodium)]
    [InlineData($"chart:{RespiratoryRate}")]
    public void GivenIndependentTier_WhenGenerated_ThenSamePatientValuesAreUncorrelated(string item) =>
        Math.Abs(SampleStatistics.Spearman(StatisticsRuns["independent"].Value.SamePatientPairs(item))).ShouldBeLessThanOrEqualTo(0.1);

    [Fact]
    public void GivenCorrelatedTier_WhenGenerated_ThenPanelPairWithConfiguredPoint9HasSpearmanAtLeastPoint85()
    {
        // Act
        List<(double, double)> pairs = StatisticsRuns["correlated"].Value.SameDrawPairs(Hemoglobin, Hematocrit);

        // Assert
        pairs.Count.ShouldBeGreaterThanOrEqualTo(5000);
        SampleStatistics.Spearman(pairs).ShouldBeGreaterThanOrEqualTo(0.85);
    }

    [Theory]
    [InlineData(Hemoglobin)]
    [InlineData(Hematocrit)]
    [InlineData($"chart:{HeartRate}")]
    public void GivenCorrelatedTier_WhenValuesSortedByEffectiveTimeWithinAStay_ThenLag1AutocorrelationIsWithinPoint1OfConfigured(string item)
    {
        // Act
        List<(double, double)> pairs = StatisticsRuns["correlated"].Value.Lag1Pairs(item);

        // Assert
        pairs.Count.ShouldBeGreaterThanOrEqualTo(5000);
        SampleStatistics.Spearman(pairs).ShouldBe(ConfiguredLag1, tolerance: 0.1);
    }

    [Fact]
    public void GivenBaselineTier_WhenGenerated_ThenPanelItemsAndDrawsStayUncorrelated()
    {
        // Act
        Measurements run = StatisticsRuns["baseline"].Value;

        // Assert: copula and AR(1) belong to the correlated tier only.
        Math.Abs(SampleStatistics.Spearman(run.SameDrawPairs(Hemoglobin, Hematocrit))).ShouldBeLessThanOrEqualTo(0.05);
        Math.Abs(SampleStatistics.Spearman(run.Lag1Pairs(Hemoglobin))).ShouldBeLessThanOrEqualTo(0.05);
    }

    [Theory]
    [MemberData(nameof(MarginalCases))]
    public void GivenTier_WhenGenerated_ThenItemMarginalMatchesIndependentTier(string tier, string item)
    {
        // Act
        List<double> values = StatisticsRuns[tier].Value.Values(item);
        List<double> independent = StatisticsRuns["independent"].Value.Values(item);

        // Assert
        values.Count.ShouldBe(independent.Count);
        SampleStatistics.KolmogorovSmirnov(values, independent).ShouldBeLessThanOrEqualTo(0.02);
    }

    [Theory]
    [MemberData(nameof(NonLabObservationKinds))]
    public void GivenLabsTierChanged_WhenGenerated_ThenOtherKindBytesUnchanged(string tier, ResourceKind kind)
    {
        // Arrange: an empty kind would make the comparison vacuous.
        GoldenRun.Get(kind).ShouldNotBeEmpty();

        // Act / Assert
        TierRun("labs", tier).ToNdjson(kind).ShouldBe(GoldenRun.ToNdjson(kind));
    }

    [Theory]
    [MemberData(nameof(CorrelatingTiers))]
    public void GivenLabsTierChanged_WhenGenerated_ThenLabObservationBytesChange(string tier) =>
        TierRun("labs", tier).ToNdjson(ResourceKind.LabObservation).ShouldNotBe(GoldenRun.ToNdjson(ResourceKind.LabObservation));

    [Theory]
    [MemberData(nameof(NonChartingValueKinds))]
    public void GivenChartingTierChanged_WhenGenerated_ThenOtherKindBytesUnchanged(string tier, ResourceKind kind)
    {
        // Arrange: an empty kind would make the comparison vacuous.
        GoldenRun.Get(kind).ShouldNotBeEmpty();

        // Act / Assert
        TierRun("charting", tier).ToNdjson(kind).ShouldBe(GoldenRun.ToNdjson(kind));
    }

    [Theory]
    [MemberData(nameof(CorrelatingTiers))]
    public void GivenChartingTierChanged_WhenGenerated_ThenEveryChartingValueKindChanges(string tier)
    {
        // Act
        InMemoryResourceWriter run = TierRun("charting", tier);

        // Assert
        ChartingValueKinds.ShouldAllBe(kind => run.ToNdjson(kind) != GoldenRun.ToNdjson(kind));
    }

    [Fact]
    public void GivenIndependentTiers_WhenBaselinesAndCorrelationsChange_ThenOutputUnchanged()
    {
        // Arrange
        EffectiveModel changed = EngineRuns.Patched("""
            {"baselines":{"718-7":{"betweenPatientShare":0.9,"lag1":-0.5},"8867-4":{"betweenPatientShare":0.2,"lag1":0.9}},
             "panels":{"blood-count":{"correlation":[[1,-0.4],[-0.4,1]]}}}
            """);

        // Act / Assert
        EngineRuns.Render(EngineRuns.Generate(changed, Seed, 0, BytePatients)).ShouldBe(EngineRuns.Render(GoldenRun));
    }

    [Theory]
    [InlineData("independent", "lab", ResourceKind.LabObservation)]
    [InlineData("independent", "chart", ResourceKind.IcuChartObservation)]
    [InlineData("baseline", "lab", ResourceKind.LabObservation)]
    [InlineData("baseline", "chart", ResourceKind.IcuChartObservation)]
    public void GivenUnchainedTierAndDensityHalved_WhenGenerated_ThenRetainedValuesKeepTheirBytes(string tier, string group, ResourceKind kind)
    {
        // Arrange
        (IReadOnlyList<byte[]> full, IReadOnlyList<byte[]> thinned) = FullAndThinned(tier, group, kind);

        // Assert
        HashSet<string> fullLines = [.. full.Select(Convert.ToBase64String)];
        thinned.ShouldAllBe(line => fullLines.Contains(Convert.ToBase64String(line)));
    }

    [Theory]
    [InlineData("lab", ResourceKind.LabObservation)]
    [InlineData("chart", ResourceKind.IcuChartObservation)]
    public void GivenCorrelatedTierAndDensityHalved_WhenGenerated_ThenRetainedObservationsKeepIdsAndTimesButValuesMove(string group, ResourceKind kind)
    {
        // Arrange: the AR(1) chain runs in time order over the stay's draws, so removing draws re-links the chain.
        (IReadOnlyList<byte[]> full, IReadOnlyList<byte[]> thinned) = FullAndThinned("correlated", group, kind);

        // Act
        Dictionary<string, (string Effective, double? Value)> fullById = full.Select(Observation).ToDictionary(o => o.Id, o => (o.Effective, o.Value), StringComparer.Ordinal);
        List<(string Id, string Effective, double? Value)> retained = [.. thinned.Select(Observation)];

        // Assert
        retained.ShouldAllBe(o => fullById.ContainsKey(o.Id) && fullById[o.Id].Effective == o.Effective);
        retained.Count(o => fullById[o.Id].Value != o.Value).ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenCorrelatedTiers_WhenPatientsGeneratedInReverseOrder_ThenEachPatientIsUnchanged()
    {
        // Arrange
        EffectiveModel model = Patched("""{"fidelity":{"labs":"correlated","charting":"correlated"}}""");
        string[] forward = EngineRuns.PerPatient(model, Seed, 0..BytePatients);
        CohortEngine engine = CohortEngine.Create(model, new EngineOptions(Seed));

        // Act
        var reversed = new string[BytePatients];
        for (int i = BytePatients - 1; i >= 0; i--)
        {
            var writer = new InMemoryResourceWriter();
            engine.GeneratePatient(i, writer);
            reversed[i] = EngineRuns.Render(writer);
        }

        // Assert
        reversed.ShouldBe(forward);
    }

    private static (IReadOnlyList<byte[]> Full, IReadOnlyList<byte[]> Thinned) FullAndThinned(string tier, string group, ResourceKind kind)
    {
        string tiers = "{\"fidelity\":{\"labs\":\"" + tier + "\",\"charting\":\"" + tier + "\"}}";
        double density = (group == "lab" ? EngineRuns.GoldenModel.Model.Volumes.Lab! : EngineRuns.GoldenModel.Model.Volumes.Chart!).Density;
        string halved = "{\"volumes\":{\"" + group + "\":{\"density\":" + (density / 2).ToString(CultureInfo.InvariantCulture) + "}}}";
        IReadOnlyList<byte[]> full = EngineRuns.Generate(Patched(tiers), Seed, 0, BytePatients).Get(kind);
        IReadOnlyList<byte[]> thinned = EngineRuns.Generate(Patched(tiers, halved), Seed, 0, BytePatients).Get(kind);
        thinned.Count.ShouldBeGreaterThan(0);
        thinned.Count.ShouldBeLessThan(full.Count);
        return (full, thinned);
    }

    // The value is null for a result written without one (a text result, or one not performed).
    private static (string Id, string Effective, double? Value) Observation(byte[] line)
    {
        var observation = (JsonObject)JsonNode.Parse(line)!;
        return (
            observation["id"]!.GetValue<string>(),
            observation["effectiveDateTime"]!.GetValue<string>(),
            observation["valueQuantity"]?["value"]?.GetValue<double>());
    }

    private static TheoryData<string, ResourceKind> Cross(IEnumerable<ResourceKind> kinds)
    {
        TheoryData<string, ResourceKind> cases = [];
        foreach (string tier in (string[])["baseline", "correlated"])
        {
            foreach (ResourceKind kind in kinds)
            {
                cases.Add(tier, kind);
            }
        }

        return cases;
    }

    private static InMemoryResourceWriter TierRun(string provider, string tier)
    {
        string key = $"{provider}:{tier}";
        lock (TierRuns)
        {
            if (!TierRuns.TryGetValue(key, out InMemoryResourceWriter? run))
            {
                run = EngineRuns.Generate(EngineRuns.Patched("{\"fidelity\":{\"" + provider + "\":\"" + tier + "\"}}"), Seed, 0, BytePatients);
                TierRuns[key] = run;
            }

            return run;
        }
    }

    private static EffectiveModel StatisticsModel(string tier) =>
        Patched(StatisticsPatch, "{\"fidelity\":{\"labs\":\"" + tier + "\",\"charting\":\"" + tier + "\"}}");

    private static EffectiveModel Patched(params string[] patches) =>
        ModelLoader.Load(
        [
            ModelLoader.ReadLayer("golden", File.ReadAllBytes(EngineRuns.GoldenPath("golden-model.json"))),
            .. patches.Select((patch, i) => new ModelLayer($"patch{i}", (JsonObject)JsonNode.Parse(patch)!)),
        ]);

    // One run's lab observations and ICU chart observations, each as (patient, encounter, draw key, effective instant, code,
    // value) in emission order, which is draw (round) index order within a stay. Chart codes are prefixed "chart:".
    private sealed class Measurements
    {
        private readonly List<(string Patient, string Encounter, string Specimen, DateTimeOffset Effective, string Code, double Value)> _rows;

        private Measurements(List<(string, string, string, DateTimeOffset, string, double)> rows) => _rows = rows;

        public static Measurements Of(EffectiveModel model)
        {
            InMemoryResourceWriter run = EngineRuns.Generate(model, Seed, 0, StatisticsPatients);
            List<(string, string, string, DateTimeOffset, string, double)> rows = [];
            foreach ((ResourceKind kind, string prefix) in (ReadOnlySpan<(ResourceKind, string)>)[(ResourceKind.LabObservation, ""), (ResourceKind.IcuChartObservation, "chart:")])
            {
                foreach (JsonObject observation in EngineRuns.Parse(run, kind).Where(o => o.ContainsKey("valueQuantity")))
                {
                    rows.Add((
                        observation["subject"]!["reference"]!.GetValue<string>(),
                        observation["encounter"]!["reference"]!.GetValue<string>(),
                        observation["specimen"]?["reference"]?.GetValue<string>() ?? observation["effectiveDateTime"]!.GetValue<string>(),
                        DateTimeOffset.Parse(observation["effectiveDateTime"]!.GetValue<string>(), CultureInfo.InvariantCulture),
                        prefix + observation["code"]!["coding"]![0]!["code"]!.GetValue<string>(),
                        observation["valueQuantity"]!["value"]!.GetValue<double>()));
                }
            }

            return new Measurements(rows);
        }

        public List<double> Values(string code) => [.. _rows.Where(r => r.Code == code).Select(r => r.Value)];

        // Consecutive values of one item within one encounter (stay), sorted by effective time as a consumer (or the
        // learner) would; OrderBy is stable, so values at one instant stay in draw order.
        public List<(double, double)> Lag1Pairs(string code) =>
        [
            .. _rows.Where(r => r.Code == code).GroupBy(r => r.Encounter, StringComparer.Ordinal)
                .Select(stay => stay.OrderBy(r => r.Effective).ToList())
                .SelectMany(stay => stay.Zip(stay.Skip(1), (a, b) => (a.Value, b.Value))),
        ];

        // The first two values of one item per patient: their correlation is the between-patient variance share.
        public List<(double, double)> SamePatientPairs(string code) =>
        [
            .. _rows.Where(r => r.Code == code).GroupBy(r => r.Patient, StringComparer.Ordinal)
                .Where(patient => patient.Count() >= 2)
                .Select(patient => (patient.First().Value, patient.Skip(1).First().Value)),
        ];

        // Two items measured on the same specimen (lab draw).
        public List<(double, double)> SameDrawPairs(string first, string second)
        {
            Dictionary<string, double> seconds = _rows.Where(r => r.Code == second).ToDictionary(r => r.Specimen, r => r.Value, StringComparer.Ordinal);
            return [.. _rows.Where(r => r.Code == first && seconds.ContainsKey(r.Specimen)).Select(r => (r.Value, seconds[r.Specimen]))];
        }
    }
}
