// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// Round-trips the panels and baselines sections: generate a corpus from the golden model at a known fidelity tier, learn
/// it back over the generating model and compare the learned correlations, panel weights and variance components with
/// the generating ones.
/// </summary>
public class PanelBaselineAnalyzerTests
{
    private const ulong Seed = 42;
    private const int Patients = 1000;
    private const int HighSharePatients = 150;

    // Golden blood count with its pair at 0.9, every lab draw at full density, both providers at the correlated tier.
    private const string CorrelatedPatch = """
        {
          "fidelity": { "labs": "correlated", "charting": "correlated" },
          "volumes": { "lab": { "density": 1 } },
          "panels": { "blood-count": { "correlation": [[1, 0.9], [0.9, 1]] } }
        }
        """;

    private static readonly Lazy<Learned> Correlated = new(() => Learned.Of(EngineRuns.Patched(CorrelatedPatch), Patients));

    [Fact]
    public void GivenCorrelatedPanelPairAtNineTenths_WhenLearned_ThenLearnedCorrelationWithinFiveHundredths()
    {
        // Act
        IReadOnlyList<IReadOnlyList<double>> correlation = Correlated.Value.Merged.Panels["blood-count"].Correlation!;

        // Assert
        correlation.Count.ShouldBe(2);
        correlation[0][0].ShouldBe(1);
        correlation[1][1].ShouldBe(1);
        correlation[0][1].ShouldBe(correlation[1][0]);
        correlation[0][1].ShouldBe(0.9, 0.05);
    }

    [Fact]
    public void GivenCorrelatedBasicMetabolicPanel_WhenLearned_ThenEveryPairWithinATenthOfTheGeneratingMatrix()
    {
        // Arrange: items of one panel correlate exactly as configured only when their shares and lag-1s are equal, so
        // pairs of unequal items are compared loosely.
        Learned learned = Correlated.Value;
        IReadOnlyList<IReadOnlyList<double>> generating = learned.Model.Model.Panels["basic-metabolic"].Correlation!;

        // Act
        IReadOnlyList<IReadOnlyList<double>> correlation = learned.Merged.Panels["basic-metabolic"].Correlation!;

        // Assert
        for (int i = 0; i < generating.Count; i++)
        {
            for (int j = 0; j < generating.Count; j++)
            {
                correlation[i][j].ShouldBe(correlation[j][i]);
                correlation[i][j].ShouldBe(generating[i][j], 0.1, $"[{i}][{j}]");
            }
        }
    }

    [Fact]
    public void GivenGoldenPanelWeights_WhenLearned_ThenWeightsAreSharesOfDraws()
    {
        // Arrange: golden weights 4, 5 and 1.
        CohortModel merged = Correlated.Value.Merged;

        // Act / Assert
        merged.Panels["blood-count"].Weight.ShouldBe(0.4, 0.03);
        merged.Panels["basic-metabolic"].Weight.ShouldBe(0.5, 0.03);
        merged.Panels["lactate"].Weight.ShouldBe(0.1, 0.03);
        merged.Panels["lactate"].Correlation.ShouldBeNull();
        merged.Panels.Values.Sum(panel => panel.Weight).ShouldBe(1, 0.0003);
    }

    [Theory]
    [InlineData("718-7")]
    [InlineData("2951-2")]
    [InlineData("2160-0")]
    [InlineData("8867-4")]
    [InlineData("8480-6")]
    public void GivenCorrelatedTier_WhenLearned_ThenLag1AndBetweenPatientShareWithinATenth(string code)
    {
        // Arrange
        Learned learned = Correlated.Value;
        BaselineSpec generating = learned.Model.Model.Baselines[code];

        // Act
        BaselineSpec baseline = learned.Merged.Baselines[code];

        // Assert
        baseline.Lag1.ShouldBe(generating.Lag1, 0.1, code);
        baseline.BetweenPatientShare.ShouldBe(generating.BetweenPatientShare, 0.1, code);
    }

    [Theory]
    [InlineData(1UL)]
    [InlineData(2UL)]
    [InlineData(3UL)]
    [InlineData(4UL)]
    [InlineData(5UL)]
    [InlineData(6UL)]
    public void GivenHighShareItemAtTheCorrelatedTier_WhenLearnedFromFewPatients_ThenLag1IsNotThrownOffByTheShare(ulong seed)
    {
        // Arrange: nine tenths of the variance is the patient's own, so only a tenth carries the chain; an estimate that
        // reads lag-1 off the lag-1 level s + (1 − s)·φ multiplies its error by 1 / (1 − s) = 10 here.
        EffectiveModel model = EngineRuns.Patched("""
            {
              "fidelity": { "labs": "correlated" },
              "volumes": { "lab": { "density": 1 } },
              "baselines": { "718-7": { "betweenPatientShare": 0.9, "lag1": 0.95 } }
            }
            """);

        // Act
        BaselineSpec baseline = Learned.Of(model, HighSharePatients, seed).Merged.Baselines["718-7"];

        // Assert
        baseline.Lag1.ShouldBe(0.95, 0.05);
    }

    [Fact]
    public void GivenBaselineTier_WhenLearned_ThenShareIsLearnedAndLag1IsNearZero()
    {
        // Arrange: the baseline tier draws each patient's random effect but chains nothing.
        Learned learned = Learned.Of(
            EngineRuns.Patched("""{"fidelity":{"labs":"baseline","charting":"baseline"},"volumes":{"lab":{"density":1}}}"""),
            Patients);

        // Act / Assert: 8867-4 rests on 285 patients, where a share's standard error is about 0.04, so it is held to 0.12.
        foreach ((string code, double tolerance) in ((string, double)[])[("718-7", 0.1), ("2160-0", 0.1), ("8867-4", 0.12)])
        {
            BaselineSpec baseline = learned.Merged.Baselines[code];
            baseline.BetweenPatientShare.ShouldBe(learned.Model.Model.Baselines[code].BetweenPatientShare, tolerance, code);
            baseline.Lag1.ShouldBe(0, 0.1, code);
        }
    }

    [Fact]
    public void GivenIndependentTier_WhenLearned_ThenBaselinesAndCorrelationsAreNearZero()
    {
        // Arrange
        Learned learned = Learned.Of(EngineRuns.Patched("""{"volumes":{"lab":{"density":1}}}"""), Patients);

        // Act / Assert
        foreach (string code in (string[])["718-7", "2951-2", "8867-4"])
        {
            BaselineSpec baseline = learned.Merged.Baselines[code];
            baseline.BetweenPatientShare.ShouldBe(0, 0.05, code);
            baseline.Lag1.ShouldBe(0, 0.1, code);
        }

        learned.Merged.Panels["blood-count"].Correlation![0][1].ShouldBe(0, 0.05);
    }

    [Fact]
    public void GivenPairwiseCorrelationsNoMatrixCanHave_WhenLearned_ThenShrunkTowardIdentityUntilPositiveDefinite()
    {
        // Arrange: draws of two items each, A~B and B~C rising together but A~C falling, so the pairwise matrix
        // [[1,1,-1],[1,1,1],[-1,1,1]] is not positive definite.
        EffectiveModel model = EngineRuns.Patched("""
            {"panels":{"basic-metabolic":{"items":["2951-2","2823-3","2160-0"],"correlation":[[1,0,0],[0,1,0],[0,0,1]]}}}
            """);
        List<CorpusRecord> records = [];
        for (int patient = 0; patient < 12; patient++)
        {
            double rising = 100 + patient;
            double falling = 200 - patient;
            AddDraw(records, $"ab-{patient}", $"p{patient}", ("2951-2", rising), ("2823-3", rising));
            AddDraw(records, $"bc-{patient}", $"p{patient}", ("2823-3", rising), ("2160-0", rising));
            AddDraw(records, $"ac-{patient}", $"p{patient}", ("2951-2", rising), ("2160-0", falling));
        }

        // Act
        JsonObject learned = LearnLabs(model, records);
        CohortModel merged = ModelLoader.Load([new ModelLayer("generating", model.Merged), new ModelLayer("learned", learned)]).Model;

        // Assert: the largest pivot of [[1,a,-a],[a,1,a],[-a,a,1]] is 1 - 2a, so the first step that works is 0.55.
        ((double)learned["support"]!["panels"]!["shrunk"]!["basic-metabolic"]!).ShouldBe(0.55);
        IReadOnlyList<IReadOnlyList<double>> correlation = merged.Panels["basic-metabolic"].Correlation!;
        correlation[0][1].ShouldBe(0.45);
        correlation[1][2].ShouldBe(0.45);
        correlation[0][2].ShouldBe(-0.45);
    }

    [Fact]
    public void GivenFewerPatientsThanTheThreshold_WhenLearned_ThenNoPanelOrBaselineIsWrittenAndCellsAreSuppressed()
    {
        // Arrange
        EffectiveModel model = EngineRuns.Patched(CorrelatedPatch);

        // Act
        Learned learned = Learned.Of(model, patients: 5);

        // Assert
        learned.Layer["panels"].ShouldBeNull();
        learned.Layer["baselines"].ShouldBeNull();
        ((long)learned.Layer["support"]!["panels"]!["suppressedCells"]!).ShouldBeGreaterThan(0);
        ((long)learned.Layer["support"]!["baselines"]!["suppressedCells"]!).ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenRecordsInAnyOrder_WhenLearnedWithSaturatedSamples_ThenSameSections()
    {
        // Arrange: samples far smaller than the corpus, so evictions happen in every order; every fault, duplicate groups
        // included.
        EffectiveModel model = EngineRuns.FaultPatched(CorrelatedPatch);
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, 200);
        CorpusRecord[] records = [.. Records(writer)];

        // Act
        JsonObject forward = LearnWithSmallSamples(model, records);
        JsonObject backward = LearnWithSmallSamples(model, Enumerable.Reverse(records));
        JsonObject interleaved = LearnWithSmallSamples(model, records.Where((_, i) => i % 2 == 0).Concat(records.Where((_, i) => i % 2 == 1)));

        // Assert
        forward["panels"].ShouldNotBeNull();
        forward["baselines"].ShouldNotBeNull();
        backward.ToJsonString().ShouldBe(forward.ToJsonString());
        interleaved.ToJsonString().ShouldBe(forward.ToJsonString());
    }

    [Fact]
    public void GivenObservationsWithoutSpecimenEncounterOrValue_WhenLearned_ThenCountedInSupportAndNotLearned()
    {
        // Arrange
        EffectiveModel model = EngineRuns.GoldenModel;
        List<CorpusRecord> records =
        [
            Lab(1, """{"code":{"coding":[{"code":"718-7"}]},"valueQuantity":{"value":13.5},"subject":{"reference":"Patient/a"}}"""),
            Lab(2, """{"code":{"coding":[{"code":"718-7"}]},"specimen":{"reference":"Specimen/s"},"subject":{"reference":"Patient/a"}}"""),
            Lab(3, """{"valueQuantity":{"value":13.5},"specimen":{"reference":"Specimen/s"},"subject":{"reference":"Patient/a"}}"""),
        ];

        // Act
        JsonObject learned = LearnLabs(model, records);

        // Assert
        JsonNode panels = learned["support"]!["panels"]!;
        ((long)panels["records"]!).ShouldBe(3);
        ((long)panels["recordsWithoutSpecimen"]!).ShouldBe(1);
        ((long)panels["recordsWithoutValue"]!).ShouldBe(1);
        ((long)panels["uncodedRecords"]!).ShouldBe(1);
        JsonNode baselines = learned["support"]!["baselines"]!;
        ((long)baselines["recordsWithoutEncounter"]!).ShouldBe(1);
        learned["panels"].ShouldBeNull();
        learned["baselines"].ShouldBeNull();
    }

    private static void AddDraw(List<CorpusRecord> records, string specimen, string patient, params (string Code, double Value)[] values)
    {
        foreach ((string code, double value) in values)
        {
            records.Add(Lab(
                records.Count + 1,
                $$"""{"code":{"coding":[{"code":"{{code}}"}]},"valueQuantity":{"value":{{value}}},"specimen":{"reference":"Specimen/{{specimen}}"},"subject":{"reference":"Patient/{{patient}}"},"encounter":{"reference":"Encounter/{{patient}}"},"effectiveDateTime":"2150-01-01T00:00:{{records.Count % 60:D2}}Z"}"""));
        }
    }

    private static CorpusRecord Lab(int line, string body) =>
        new("lab.ndjson", line, Encoding.UTF8.GetBytes("""{"resourceType":"Observation",""" + body[1..]));

    // Learns hand-written lab observations, resolved by file name, over the base model's panel definitions.
    private static JsonObject LearnLabs(EffectiveModel model, IEnumerable<CorpusRecord> records)
    {
        var learner = new ModelLearner(KindMap.Parse("""{"byFile":{"lab":"LabObservation"}}"""u8), new LearnOptions(), model.Model);
        foreach (CorpusRecord record in records)
        {
            learner.Observe(record);
        }

        return learner.CompleteExact();
    }

    private static JsonObject LearnWithSmallSamples(EffectiveModel model, IEnumerable<CorpusRecord> records)
    {
        var options = new LearnOptions();
        var faults = new FaultCensus(options);
        var items = new ItemAnalyzer(options, faults);
        var learner = new ModelLearner(
            KindMap.ForEngine(model),
            options,
            [items, new PanelAnalyzer(model.Model.Panels, faults, items, sampleCapacity: 100), new BaselineAnalyzer(faults, valueBudget: 400)],
            faults);
        foreach (CorpusRecord record in records)
        {
            learner.Observe(record);
        }

        return learner.CompleteExact();
    }

    private static IEnumerable<CorpusRecord> Records(InMemoryResourceWriter writer) =>
        ResourceKinds.All.SelectMany(info => writer.Get(info.Kind).Select((json, line) => new CorpusRecord($"{info.PathSegment}.ndjson", line + 1, json)));

    private sealed record Learned(EffectiveModel Model, JsonObject Layer, CohortModel Merged)
    {
        public static Learned Of(EffectiveModel model, int patients, ulong seed = Seed)
        {
            InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, seed, 0, patients);
            var learner = new ModelLearner(KindMap.ForEngine(model), new LearnOptions(), model.Model);
            foreach (CorpusRecord record in Records(writer))
            {
                learner.Observe(record);
            }

            JsonObject layer = learner.CompleteExact();
            CohortModel merged = ModelLoader.Load([new ModelLayer("generating", model.Merged), new ModelLayer("learned", layer)]).Model;
            return new Learned(model, layer, merged);
        }
    }
}
