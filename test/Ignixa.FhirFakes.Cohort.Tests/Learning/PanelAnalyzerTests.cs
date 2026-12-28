// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Verification;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// The panels learner on hand-written lab draws: corpora whose draws the base model's panels explain are re-weighted over
/// the base panels, and corpora whose lab codes share nothing (or too little) with them get panels derived from their own
/// co-drawn code sets, which replace the base panels when the layer is merged.
/// </summary>
public class PanelAnalyzerTests
{
    private const int Patients = 20;

    // A code of the default model's blood count panel.
    private const string BaseCode = "718-7";

    private static readonly Lazy<EffectiveModel> Default = new(ModelLoader.LoadDefault);

    [Fact]
    public void GivenDrawsWhoseCodesShareNothingWithTheBasePanels_WhenLearned_ThenPanelsAreLearnedFromTheCodeSetsAndReplaceTheBasePanels()
    {
        // Arrange: two draws of a, b, c and one of d, e per patient.
        var corpus = new LabCorpus();
        corpus.ForEachPatient(2, ["loc-a", "loc-b", "loc-c"]);
        corpus.ForEachPatient(1, ["loc-d", "loc-e"]);

        // Act
        JsonObject learned = corpus.Learn();
        CohortModel merged = MergeOverDefault(learned);

        // Assert
        JsonObject panels = learned["panels"]!.AsObject();
        foreach (string basePanel in Default.Value.Model.Panels.Keys)
        {
            panels.ContainsKey(basePanel).ShouldBeTrue(basePanel);
            panels[basePanel].ShouldBeNull(basePanel);
        }

        merged.Panels.Keys.ShouldBe(["learned-01", "learned-02"]);
        merged.Panels["learned-01"].Items.ShouldBe(["loc-a", "loc-b", "loc-c"]);
        merged.Panels["learned-01"].Weight.ShouldBe(0.6667);
        merged.Panels["learned-02"].Items.ShouldBe(["loc-d", "loc-e"]);
        merged.Panels["learned-02"].Weight.ShouldBe(0.3333);
        merged.Panels["learned-01"].Correlation!.Count.ShouldBe(3);
        merged.Panels["learned-02"].Correlation!.Count.ShouldBe(2);
        merged.Items.Lab.Keys.ShouldContain("loc-e");
        JsonNode support = learned["support"]!["panels"]!;
        ((string)support["definitions"]!).ShouldBe("corpus");
        ((long)support["drawsOnBasePanels"]!).ShouldBe(0);
    }

    [Fact]
    public void GivenACoDrawnCodeTheCatalogSuppresses_WhenPanelsAreLearned_ThenNoPanelListsItAndItsDrawsCountForTheRest()
    {
        // Arrange: loc-f is drawn with a, b and c on every patient, so their code set clears the threshold, but it has no
        // display, so the catalog withholds it.
        var corpus = new LabCorpus();
        corpus.WithoutDisplay("loc-f");
        corpus.ForEachPatient(2, ["loc-a", "loc-b", "loc-c", "loc-f"]);
        corpus.ForEachPatient(1, ["loc-d", "loc-e"]);

        // Act
        JsonObject learned = corpus.Learn();
        CohortModel merged = MergeOverDefault(learned);

        // Assert
        merged.Items.Lab.ShouldNotContainKey("loc-f");
        merged.Panels.Keys.ShouldBe(["learned-01", "learned-02"]);
        merged.Panels["learned-01"].Items.ShouldBe(["loc-a", "loc-b", "loc-c"]);
        merged.Panels["learned-01"].Weight.ShouldBe(0.6667);
        ((long)learned["support"]!["panels"]!["suppressedCells"]!).ShouldBe(0);
    }

    [Fact]
    public void GivenExactlyHalfTheDrawsOnABasePanel_WhenLearned_ThenTheBasePanelsAreReweighted()
    {
        // Arrange: one of every patient's two draws measures a blood count item.
        var corpus = new LabCorpus();
        corpus.ForEachPatient(1, [BaseCode]);
        corpus.ForEachPatient(1, ["loc-d", "loc-e"]);

        // Act
        JsonObject learned = corpus.Learn();

        // Assert
        JsonNode support = learned["support"]!["panels"]!;
        ((string)support["definitions"]!).ShouldBe("base");
        ((long)support["drawsOnBasePanels"]!).ShouldBe(Patients);
        ((long)support["sampledDraws"]!).ShouldBe(2 * Patients);
        MergeOverDefault(learned).Panels["blood-count"].Weight.ShouldBe(1);
    }

    [Fact]
    public void GivenTooFewDrawsOnBasePanelsAndNoCodeSetOnEnoughPatients_WhenLearned_ThenTheBasePanelsAreReweighted()
    {
        // Arrange: three blood count items, each on 14 patients, drawn in pairs that each rest on 7; and 25 draws of a
        // local code on 5 patients, too few for the catalog, outnumbering the 21 blood count draws.
        string[] bloodCount = [.. Default.Value.Model.Panels["blood-count"].Items.Take(3)];
        var corpus = new LabCorpus();
        corpus.ForPatients(7, 1, [bloodCount[0], bloodCount[1]]);
        corpus.ForPatients(7, 1, [bloodCount[1], bloodCount[2]], firstPatient: 7);
        corpus.ForPatients(7, 1, [bloodCount[0], bloodCount[2]], firstPatient: 14);
        corpus.ForPatients(5, 5, ["loc-z"], firstPatient: 21);

        // Act
        JsonObject learned = corpus.Learn();

        // Assert
        JsonNode support = learned["support"]!["panels"]!;
        ((string)support["definitions"]!).ShouldBe("base");
        ((long)support["drawsOnBasePanels"]!).ShouldBe(21);
        ((long)support["sampledDraws"]!).ShouldBe(46);
        MergeOverDefault(learned).Panels["blood-count"].Weight.ShouldBe(1);
    }

    [Fact]
    public void GivenMoreThanNinetyNineDerivedPanels_WhenLearned_ThenNamesArePaddedSoTheirOrderIsTheRankOrderTiesFollow()
    {
        // Arrange: 101 single-code sets on two patients each, ranked by code; a thin draw of m010 and m099 shares one code
        // with the 11th and the 100th panel alike, so it goes to the 11th, the first in rank and so in name.
        var corpus = new LabCorpus();
        for (int set = 0; set < 101; set++)
        {
            corpus.ForPatients(2, 1, [string.Create(CultureInfo.InvariantCulture, $"m{set:D3}")], firstPatient: 2 * set);
        }

        corpus.ForPatients(1, 1, ["m010", "m099"], firstPatient: 300);

        // Act
        CohortModel merged = MergeOverDefault(corpus.Learn(minPatientsPerCell: 2));

        // Assert
        string[] names = [.. merged.Panels.Keys];
        names.Length.ShouldBe(101);
        names.ShouldAllBe(name => name.Length == "learned-001".Length);
        names.Select(name => merged.Panels[name].Items.Single())
            .ShouldBe(Enumerable.Range(0, 101).Select(set => string.Create(CultureInfo.InvariantCulture, $"m{set:D3}")));
        merged.Panels["learned-011"].Weight.ShouldBe(SectionCells.Round(3.0 / 203, SectionCells.ShareDecimals));
        merged.Panels["learned-100"].Weight.ShouldBe(SectionCells.Round(2.0 / 203, SectionCells.ShareDecimals));
    }

    [Fact]
    public void GivenAModelWithALongTailOfThinPanels_WhenASampleIsLearnedForVerification_ThenItIsWeighedOverTheModelsPanelsAndNeverDerived()
    {
        // Arrange: a sample whose draws mostly fall on thin panels of the model, while one panel's code set is well supported.
        (EffectiveModel model, CorpusRecord[] records) = LongTailSample();

        // Act
        JsonObject derived = LabCorpus.Learn(records, model, forVerification: false);
        JsonObject weighed = LabCorpus.Learn(records, model, forVerification: true);

        // Assert: a plain learner would derive panels here; the verifying one keeps the model's.
        ((string)derived["support"]!["panels"]!["definitions"]!).ShouldBe("corpus");
        ((string)weighed["support"]!["panels"]!["definitions"]!).ShouldBe("base");
        JsonObject panels = weighed["panels"]!.AsObject();
        panels.Select(entry => entry.Key).Order(StringComparer.Ordinal).ShouldBe(model.Model.Panels.Keys.Order(StringComparer.Ordinal));
        panels.ShouldAllBe(entry => entry.Value != null && entry.Value["items"] == null);
        ((double)panels["heavy"]!["weight"]!).ShouldBe(1);
    }

    [Fact]
    public void GivenASampleWhosePanelsWereDerived_WhenVerified_ThenThePanelCheckFailsInsteadOfComparingPanelsByName()
    {
        // Arrange
        (EffectiveModel model, CorpusRecord[] records) = LongTailSample();
        JsonObject derived = LabCorpus.Learn(records, model, forVerification: false);

        // Act
        VerificationReport report = ModelVerifier.Verify(model, derived);
        VerificationReport weighed = ModelVerifier.Verify(model, LabCorpus.Learn(records, model, forVerification: true));

        // Assert
        VerificationCheck check = report.Checks.Single(c => c.Path.StartsWith("$.panels", StringComparison.Ordinal));
        check.Path.ShouldBe("$.panels");
        check.Status.ShouldBe(CheckStatus.Fail);
        check.Note!.ShouldContain("derived");
        weighed.Checks.Where(c => c.Path.StartsWith("$.panels", StringComparison.Ordinal)).ShouldAllBe(c => c.Status != CheckStatus.Fail);
        weighed.Checks.ShouldAllBe(c => !c.Path.Contains("learned-", StringComparison.Ordinal));
    }

    [Fact]
    public void GivenACodeSetOnTooFewPatients_WhenPanelsAreLearned_ThenItIsSuppressedAndItsDrawsFoldIntoThePanelSharingMostCodes()
    {
        // Arrange: a draw of a and b alone, on five patients, is no panel of its own.
        var corpus = new LabCorpus();
        corpus.ForEachPatient(2, ["loc-a", "loc-b", "loc-c"]);
        corpus.ForEachPatient(1, ["loc-d", "loc-e"]);
        corpus.ForPatients(5, 1, ["loc-a", "loc-b"]);

        // Act
        JsonObject learned = corpus.Learn();
        CohortModel merged = MergeOverDefault(learned);

        // Assert
        merged.Panels.Keys.ShouldBe(["learned-01", "learned-02"]);
        merged.Panels["learned-01"].Weight.ShouldBe(SectionCells.Round(45.0 / 65, SectionCells.ShareDecimals));
        ((long)learned["support"]!["panels"]!["suppressedCells"]!).ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenLearnedPanelsSharingItems_WhenLearned_ThenOnlyTheMoreFrequentOneIsCorrelatedAndTheModelLoads()
    {
        // Arrange: a and b are drawn both with c and, less often, with d.
        var corpus = new LabCorpus();
        corpus.ForEachPatient(2, ["loc-a", "loc-b", "loc-c"]);
        corpus.ForEachPatient(1, ["loc-a", "loc-b", "loc-d"]);

        // Act
        JsonObject learned = corpus.Learn();
        CohortModel merged = MergeOverDefault(learned);

        // Assert
        merged.Panels["learned-01"].Items.ShouldBe(["loc-a", "loc-b", "loc-c"]);
        merged.Panels["learned-01"].Correlation.ShouldNotBeNull();
        merged.Panels["learned-02"].Items.ShouldBe(["loc-a", "loc-b", "loc-d"]);
        merged.Panels["learned-02"].Correlation.ShouldBeNull();
    }

    [Fact]
    public void GivenMostDrawsOnABasePanel_WhenLearned_ThenTheBasePanelsAreReweightedAndNoPanelIsDerived()
    {
        // Arrange: two of every patient's three draws measure a blood count item.
        var corpus = new LabCorpus();
        corpus.ForEachPatient(2, [BaseCode]);
        corpus.ForEachPatient(1, ["loc-d", "loc-e"]);

        // Act
        JsonObject learned = corpus.Learn();
        CohortModel merged = MergeOverDefault(learned);

        // Assert
        merged.Panels.Keys.Order(StringComparer.Ordinal).ShouldBe(Default.Value.Model.Panels.Keys.Order(StringComparer.Ordinal));
        merged.Panels["blood-count"].Weight.ShouldBe(1);
        JsonNode support = learned["support"]!["panels"]!;
        ((string)support["definitions"]!).ShouldBe("base");
        ((long)support["drawsOnBasePanels"]!).ShouldBe(2 * Patients);
        ((long)support["recordsOutsidePanels"]!).ShouldBe(2 * Patients);
    }

    [Fact]
    public void GivenFewerThanHalfTheDrawsOnBasePanels_WhenLearned_ThenPanelsAreDerivedFromEveryKeptCode()
    {
        // Arrange: one of every patient's three draws measures a blood count item.
        var corpus = new LabCorpus();
        corpus.ForEachPatient(1, [BaseCode]);
        corpus.ForEachPatient(2, ["loc-d", "loc-e"]);

        // Act
        JsonObject learned = corpus.Learn();
        CohortModel merged = MergeOverDefault(learned);

        // Assert
        merged.Panels.Keys.ShouldBe(["learned-01", "learned-02"]);
        merged.Panels["learned-01"].Items.ShouldBe(["loc-d", "loc-e"]);
        merged.Panels["learned-02"].Items.ShouldBe([BaseCode]);
        ((string)learned["support"]!["panels"]!["definitions"]!).ShouldBe("corpus");
    }

    [Fact]
    public void GivenRecordsInAnyOrder_WhenPanelsAreLearnedWithASaturatedSample_ThenSameSection()
    {
        // Arrange: a sample of 50 draws of the 80, so evictions happen in every order.
        var corpus = new LabCorpus();
        corpus.ForEachPatient(2, ["loc-a", "loc-b", "loc-c"]);
        corpus.ForEachPatient(1, ["loc-a", "loc-b", "loc-d"]);
        corpus.ForEachPatient(1, ["loc-d", "loc-e"]);
        CorpusRecord[] records = [.. corpus.Records];

        // Act
        JsonObject forward = LabCorpus.Learn(records, sampleCapacity: 50);
        JsonObject backward = LabCorpus.Learn(Enumerable.Reverse(records), sampleCapacity: 50);
        JsonObject interleaved = LabCorpus.Learn(records.Where((_, i) => i % 2 == 0).Concat(records.Where((_, i) => i % 2 == 1)), sampleCapacity: 50);

        // Assert
        forward["panels"].ShouldNotBeNull();
        ((long)forward["support"]!["panels"]!["sampledDraws"]!).ShouldBe(50);
        backward.ToJsonString().ShouldBe(forward.ToJsonString());
        interleaved.ToJsonString().ShouldBe(forward.ToJsonString());
    }

    [Fact]
    public void GivenTheLearnedLayer_WhenMadeRelativeToTheDefault_ThenItLoadsWithTheLearnedPanelsAndNoPanelIsReconciled()
    {
        // Arrange
        var corpus = new LabCorpus();
        corpus.ForEachPatient(2, ["loc-a", "loc-b", "loc-c"]);
        corpus.ForEachPatient(1, ["loc-d", "loc-e"]);
        JsonObject learned = corpus.Learn();

        // Act
        (JsonObject layer, IReadOnlyList<string> reconciled) = LearnedLayer.RelativeTo(Default.Value.Merged, learned);
        CohortModel merged = MergeOverDefault(layer);

        // Assert: the base lab items the learned catalog replaces lose their baselines; no panel needs reconciling.
        reconciled.ShouldNotContain(path => path.StartsWith("$.panels", StringComparison.Ordinal));
        merged.Panels.Keys.ShouldBe(["learned-01", "learned-02"]);
        merged.Items.Lab.Keys.Order(StringComparer.Ordinal).ShouldBe(["loc-a", "loc-b", "loc-c", "loc-d", "loc-e"]);
    }

    private static CohortModel MergeOverDefault(JsonObject layer) =>
        ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("learned", layer)]).Model;

    // The default model with its panels replaced by one panel of two items and a tail of 30 one-item panels, all weighted
    // alike, and a sample of it whose two-item panel rests on 12 patients (24 draws) while each tail panel rests on 3
    // (90 draws in all): most draws fall on thin panels, yet one code set is supported.
    private static (EffectiveModel Model, CorpusRecord[] Records) LongTailSample()
    {
        string[] codes = [.. Default.Value.Model.Items.Lab.Keys];
        var panels = new JsonObject();
        foreach (string name in Default.Value.Model.Panels.Keys)
        {
            panels[name] = null;
        }

        panels["heavy"] = new JsonObject { ["items"] = new JsonArray(codes[0], codes[1]), ["weight"] = 1 };
        for (int tail = 0; tail < 30; tail++)
        {
            panels[string.Create(CultureInfo.InvariantCulture, $"tail-{tail:D2}")] = new JsonObject { ["items"] = new JsonArray(codes[2 + tail]), ["weight"] = 1 };
        }

        EffectiveModel model = ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("panels", new JsonObject { ["panels"] = panels })]);
        var corpus = new LabCorpus();
        corpus.ForPatients(12, 2, [codes[0], codes[1]]);
        for (int tail = 0; tail < 30; tail++)
        {
            corpus.ForPatients(3, 1, [codes[2 + tail]], firstPatient: 12 + (3 * tail));
        }

        return (model, [.. corpus.Records]);
    }

    // Hand-written lab observations, each draw a specimen of one patient, with values that vary by patient and draw.
    private sealed class LabCorpus
    {
        private readonly List<CorpusRecord> _records = [];
        private readonly HashSet<string> _withoutDisplay = new(StringComparer.Ordinal);
        private int _specimens;

        public IReadOnlyList<CorpusRecord> Records => _records;

        public static JsonObject Learn(IEnumerable<CorpusRecord> records, int sampleCapacity)
        {
            var options = new LearnOptions();
            var faults = new FaultCensus(options);
            var items = new ItemAnalyzer(options, faults);
            var learner = new ModelLearner(
                KindMap.Parse("""{"byFile":{"lab":"LabObservation"}}"""u8),
                options,
                [items, new PanelAnalyzer(Default.Value.Model.Panels, faults, items, sampleCapacity)],
                faults);
            return Complete(learner, records);
        }

        // Learns over model with the built-in analyzers: as a verification sample, or as a plain layer.
        public static JsonObject Learn(IEnumerable<CorpusRecord> records, EffectiveModel model, bool forVerification)
        {
            KindMap kinds = KindMap.Parse("""{"byFile":{"lab":"LabObservation"}}"""u8);
            ModelLearner learner = forVerification
                ? ModelLearner.ForVerification(kinds, new LearnOptions(), model.Model)
                : new ModelLearner(kinds, new LearnOptions(), model.Model);
            return Complete(learner, records);
        }

        private static JsonObject Complete(ModelLearner learner, IEnumerable<CorpusRecord> records)
        {
            foreach (CorpusRecord record in records)
            {
                learner.Observe(record);
            }

            return learner.CompleteExact();
        }

        public void ForEachPatient(int drawsPerPatient, string[] codes) => ForPatients(Patients, drawsPerPatient, codes);

        public void ForPatients(int patients, int drawsPerPatient, string[] codes, int firstPatient = 0)
        {
            for (int patient = firstPatient; patient < firstPatient + patients; patient++)
            {
                for (int draw = 0; draw < drawsPerPatient; draw++)
                {
                    string specimen = string.Create(CultureInfo.InvariantCulture, $"s{_specimens++}");
                    for (int c = 0; c < codes.Length; c++)
                    {
                        double value = 10 + (10 * c) + ((((patient * 7) + (draw * 3) + (c * 5) + _specimens) % 19) / 2.0);
                        _records.Add(Lab(codes[c], value, specimen, patient));
                    }
                }
            }
        }

        // Records of the code carry no display, so the catalog withholds it however many patients it rests on.
        public void WithoutDisplay(string code) => _withoutDisplay.Add(code);

        public JsonObject Learn(int minPatientsPerCell = 10) =>
            Complete(new ModelLearner(KindMap.Parse("""{"byFile":{"lab":"LabObservation"}}"""u8), new LearnOptions(minPatientsPerCell), Default.Value.Model), _records);

        private CorpusRecord Lab(string code, double value, string specimen, int patient)
        {
            string display = _withoutDisplay.Contains(code) ? string.Empty : $",\"display\":\"Analyte {code}\"";
            return new(
                "lab.ndjson",
                _records.Count + 1,
                Encoding.UTF8.GetBytes(string.Create(
                    CultureInfo.InvariantCulture,
                    $$"""{"resourceType":"Observation","status":"final","code":{"coding":[{"system":"http://example.org/lab","code":"{{code}}"{{display}}}]},"valueQuantity":{"value":{{value}},"unit":"mg/dL","system":"http://unitsofmeasure.org","code":"mg/dL"},"specimen":{"reference":"Specimen/{{specimen}}"},"subject":{"reference":"Patient/p{{patient}}"},"encounter":{"reference":"Encounter/e{{patient}}"},"effectiveDateTime":"2150-01-01T00:{{_records.Count / 60 % 60:D2}}:{{_records.Count % 60:D2}}Z"}""")));
        }
    }
}
