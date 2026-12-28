// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.Cohort.Tests.Verification;
using Ignixa.FhirFakes.Cohort.Verification;
using Ignixa.FhirFakes.DataQuality;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// The learner reads catalogued faults from their bytes: every rate it writes is the share of the resources of a kind that
/// could show the fault and do, so <c>learn(generate(M))</c> recovers <c>min(1, scale · rate)</c>; nothing it does not
/// recognise is learned as a fault, only counted under <c>support.messiness.unclassified</c>, which verify warns about;
/// and faulted values and copies never reach the other sections.
/// </summary>
public class MessinessAnalyzerTests
{
    private const ulong Seed = 42;
    private const int Patients = 400;

    // Two-sided normal quantile for about one false alarm in 15,000 comparisons: each corpus is compared cell by cell.
    private const double Z = 4;

    // Rates are written to six decimals.
    private const double RateRounding = 0.0000005;

    private const string ThinDefault = """
        { "volumes": { "chart": { "density": 0.05 }, "lab": { "density": 0.1 }, "medication": { "density": 0.1 }, "icuMedication": { "density": 0.1 }, "output": { "density": 0.1 } } }
        """;

    // Every cell is written, so every rate can be compared.
    private static readonly LearnOptions EveryCell = new(MinPatientsPerCell: 1);

    public static TheoryData<string> Models => ["default", "golden-faults"];

    [Theory]
    [MemberData(nameof(Models))]
    public void GivenCorpusAtScaleThree_WhenLearned_ThenEveryRateIsWithinBinomialBoundsOfThreeTimesTheModelRate(string name)
    {
        // Arrange
        EffectiveModel model = Model(name);
        EffectiveModel scaled = VerifierSamples.Patched(model, """{ "messiness": { "scale": 3 } }""");

        // Act
        (JsonObject learned, _) = VerifierSamples.LearnInProcess(scaled, model, Patients, Seed, EveryCell, ledger: null);

        // Assert
        ((double)learned["messiness"]!["scale"]!).ShouldBe(1);
        List<string> missing = [];
        foreach (FaultEntry fault in FaultCatalogue.All)
        {
            foreach (ResourceKind kind in fault.AppliesTo)
            {
                string kindName = ResourceKinds.Get(kind).Name;
                if (learned["messiness"]?["faults"]?[fault.Name]?[kindName] is not { } rate)
                {
                    missing.Add($"{fault.Name}.{kindName}");
                    continue;
                }

                double expected = Math.Min(1, 3 * Rate(model, fault.Kind, kind));
                long trials = Trials(learned, fault.Name, kindName);
                double allowance = (Z * Math.Sqrt(expected * (1 - expected) / trials)) + RateRounding;
                ((double)rate).ShouldBe(expected, allowance, $"{fault.Name}.{kindName} over {trials} trials");
            }
        }

        // Every fault is learned on every kind it applies to, but where its trials cannot occur: with free text on every
        // coded record at this scale, the golden model's coded kinds have no coding to fall back from.
        string[] coded = ["EdCondition", "EdMedicationStatement", "EdProcedure", "HospitalCondition", "HospitalProcedure", "IcuProcedure"];
        missing.ShouldBe(name == "golden-faults" ? [.. coded.Select(kind => $"CodeSystemFallback.{kind}")] : [], ignoreOrder: true);
        Unclassified(learned).ShouldBeEmpty();
    }

    [Theory]
    [MemberData(nameof(Models))]
    public void GivenCleanCorpus_WhenLearned_ThenEveryRateIsZeroAndNothingIsUnclassified(string name)
    {
        // Arrange
        EffectiveModel model = Model(name);
        EffectiveModel clean = VerifierSamples.CleanBase(model);

        // Act
        (JsonObject learned, _) = VerifierSamples.LearnInProcess(clean, model, Patients, Seed, EveryCell, ledger: null);

        // Assert: no clean value, unit, text, code, date, link or record looks like a fault.
        JsonObject faults = learned["messiness"]!["faults"]!.AsObject();
        faults.Count.ShouldBe(FaultCatalogue.All.Count);
        foreach ((string fault, JsonNode? byKind) in faults)
        {
            foreach ((string kind, JsonNode? rate) in byKind!.AsObject())
            {
                ((double)rate!).ShouldBe(0, $"{fault}.{kind}");
            }
        }

        Unclassified(learned).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("reversed")]
    [InlineData("shuffled")]
    public void GivenAFaultCorpusInAnotherOrder_WhenLearned_ThenTheWholeLayerIsIdentical(string order)
    {
        // Arrange: every fault on every kind, duplicate groups (exact and duplicate-identifier copies) included.
        EffectiveModel model = EngineRuns.FaultGoldenModel;
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, 200);
        CorpusRecord[] forward = [.. Records(writer, ResourceKind.Patient, (_, _) => { })];
        CorpusRecord[] reordered = order == "reversed"
            ? [.. Enumerable.Reverse(forward)]
            : [.. forward.Select((record, index) => (Record: record, Order: StableHash.Mix((ulong)index + 5))).OrderBy(pair => pair.Order)
                .Select((pair, line) => new CorpusRecord($"part-{line % 3}.ndjson", line + 1, pair.Record.Json))];

        // Act
        string expected = Learn(model, forward).ToJsonString();
        string actual = Learn(model, reordered).ToJsonString();

        // Assert
        actual.ShouldBe(expected);
        expected.ShouldContain("\"DuplicateIdentifier\"");
    }

    [Fact]
    public void GivenMessyCorpus_WhenLearned_ThenItemTablesHoldNoSentinelOrImplausibleValue()
    {
        // Arrange: sentinels and implausible readings on a tenth of every measured kind's values.
        EffectiveModel model = EngineRuns.FaultGoldenModel;

        // Act
        (JsonObject learned, _) = VerifierSamples.LearnInProcess(model, model, Patients, Seed, new LearnOptions(), ledger: null);
        CohortModel merged = ModelLoader.Load([new ModelLayer("base", model.Merged), new ModelLayer("learned", learned)]).Model;

        // Assert: every learned table stays within the reach of the generating one (implausible readings lie ten times beyond).
        foreach ((string catalog, IReadOnlyDictionary<string, ItemSpec> items, _) in model.Model.Items.MeasuredCatalogs())
        {
            IReadOnlyDictionary<string, ItemSpec> learnedItems = merged.Items.MeasuredCatalogs().Single(entry => entry.Name == catalog).Catalog;
            foreach ((string code, ItemSpec item) in items)
            {
                IDistribution generating = DistributionFactory.Create(item.Values, "$");
                double reach = Math.Max(1, Math.Max(Math.Abs(generating.Sample(0)), Math.Abs(generating.Sample(1))));
                DistributionSpec values = learnedItems[code].Values;
                values.Family.ShouldBe("quantiles", $"{catalog}.{code}");
                values.Knots!.ShouldAllBe(knot => Math.Abs(knot) <= reach * 1.01, $"{catalog}.{code}");
            }
        }
    }

    [Fact]
    public void GivenDuplicates_WhenLearned_ThenOtherSectionsSeeEveryRecordButTheExactCopies()
    {
        // Arrange
        EffectiveModel model = FaultModels.WithFaults(scale: 1, rate: 0.3, FaultKind.ExactDuplicate, FaultKind.DuplicateIdentifier);
        var ledger = new RecordingFaultLedger();

        // Act
        (JsonObject learned, long records) = VerifierSamples.LearnInProcess(model, model, 100, Seed, new LearnOptions(), ledger);

        // Assert: exact copies are withheld; every member of a duplicate-identifier group is examined.
        int copies = ledger.Records.Count(record => record.Fault == FaultKind.ExactDuplicate);
        copies.ShouldBeGreaterThan(50);
        ledger.Records.Count(record => record.Fault == FaultKind.DuplicateIdentifier).ShouldBeGreaterThan(50);
        JsonNode support = learned["support"]!;
        ((long)support["records"]!).ShouldBe(records);
        ((long)support["messiness"]!["records"]!).ShouldBe(records - copies);
        ((long)support["messiness"]!["copies"]!).ShouldBe(copies);
        long measured = 0;
        CohortEngine engine = CohortEngine.Create(model, new EngineOptions(Seed));
        var writer = new InMemoryResourceWriter();
        for (long patient = 0; patient < 100; patient++)
        {
            engine.GeneratePatient(patient, writer);
        }

        foreach ((_, ResourceKind kind) in ItemAnalyzer.MeasuredCatalogs)
        {
            measured += writer.Get(kind).Count;
        }

        ((long)support["baselines"]!["records"]!).ShouldBe(measured - copies);
    }

    [Fact]
    public void GivenAnUncataloguedOddity_WhenLearnedAndVerified_ThenItIsUnclassifiedAndVerifyWarnsWithoutFailing()
    {
        // Arrange: one ED vital sign marked corrected, a status the catalogue only gives results of other kinds.
        EffectiveModel model = EngineRuns.GoldenModel;
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, 100);
        List<CorpusRecord> records = [.. Records(writer, ResourceKind.EdVitalSignsObservation, (line, resource) =>
        {
            if (line == 3)
            {
                resource["status"] = "corrected";
            }
        })];

        // Act
        JsonObject learned = Learn(model, records);
        VerificationReport report = ModelVerifier.Verify(model, learned);

        // Assert
        Unclassified(learned).ShouldBe([("EdVitalSignsObservation.status", 1L)]);
        ((double)learned["messiness"]!["faults"]!["CorrectedStatus"]!["LabObservation"]!).ShouldBe(0);
        VerificationCheck warning = report.Checks.Single(check => check.Status == CheckStatus.Warn);
        warning.Name.ShouldBe(VerificationThresholds.UnclassifiedFaultsName);
        warning.Path.ShouldBe("$.support.messiness.unclassified['EdVitalSignsObservation.status']");
        warning.Measured.ShouldBe(1);
        report.Checks.ShouldNotContain(check => check.Status == CheckStatus.Fail && check.Path.StartsWith("$.messiness", StringComparison.Ordinal));
        report.Summary().ShouldContain("1 warned");
        report.ToMarkdown().ShouldContain("| WARN | unclassifiedFaults |");
    }

    [Theory]
    [InlineData("accession")]
    [InlineData("placeholder")]
    public void GivenLabIdentifiersSharedAcrossResults_WhenLearned_ThenNoResultIsWithheldAndNoDuplicateRateIsLearned(string sharing)
    {
        // Arrange: every result of a draw carries its specimen's accession number, or every result one placeholder number.
        EffectiveModel model = EngineRuns.GoldenModel;
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, 100);
        List<CorpusRecord> edited = [.. Records(writer, ResourceKind.LabObservation, (_, resource) =>
            resource["identifier"]![0]!["value"] = sharing == "accession" ? (string)resource["specimen"]!["reference"]! : "N/A")];

        // Act
        JsonObject learned = Learn(model, edited);
        JsonObject clean = Learn(model, Records(writer, ResourceKind.LabObservation, (_, _) => { }));

        // Assert: results of one draw differ by code, and a placeholder's results by content; none is a copy.
        learned["items"]!.ToJsonString().ShouldBe(clean["items"]!.ToJsonString());
        learned["support"]!["messiness"]!["copies"]!.GetValue<long>().ShouldBe(0);
        if (sharing == "accession")
        {
            ((double)learned["messiness"]!["faults"]!["DuplicateIdentifier"]!["LabObservation"]!).ShouldBe(0);
            Unclassified(learned).ShouldBeEmpty();
        }
        else
        {
            learned["messiness"]!["faults"]!["DuplicateIdentifier"]!["LabObservation"].ShouldBeNull();
            learned["messiness"]!["faults"]!["ExactDuplicate"]!["LabObservation"].ShouldBeNull();
            Unclassified(learned).ShouldHaveSingleItem().Path.ShouldBe("LabObservation.identifier");
        }
    }

    [Fact]
    public void GivenLabCodesInALocalSystemWithAFewLoincCodings_WhenLearned_ThenTheLocalSystemIsStandard()
    {
        // Arrange: 99% of lab results coded in a local system, 1% in LOINC.
        EffectiveModel model = EngineRuns.GoldenModel;
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, 100);
        List<CorpusRecord> records = [.. Records(writer, ResourceKind.LabObservation, (line, resource) =>
        {
            if (line % 100 != 0)
            {
                resource["code"]!["coding"]![0]!["system"] = "http://example.org/lab-codes";
            }
        })];

        // Act
        JsonObject learned = Learn(model, records, new LearnOptions(MinPatientsPerCell: 1));

        // Assert: at most the LOINC minority is a fallback from the element's local standard.
        ((double)learned["messiness"]!["faults"]!["CodeSystemFallback"]!["LabObservation"]!).ShouldBeLessThan(0.02);
        learned["items"]!["lab"]!.AsObject().ShouldAllBe(entry => (string?)entry.Value!["system"] == "http://example.org/lab-codes");
    }

    [Fact]
    public void GivenCodesFallingBackToTheModelsLocalSystemMoreOftenThanNot_WhenLearnedForThatModel_ThenTheFallbackRateIsMeasured()
    {
        // Arrange: over half of the hospital diagnoses fall back to the local code system, so it is the modal system.
        EffectiveModel model = FaultModels.WithFaults(scale: 1, (FaultKind.CodeSystemFallback, ResourceKind.HospitalCondition, 0.6));
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, 200);

        // Act
        JsonObject learned = Learn(model, Records(writer, ResourceKind.HospitalCondition, (_, _) => { }));

        // Assert
        ((double)learned["messiness"]!["faults"]!["CodeSystemFallback"]!["HospitalCondition"]!).ShouldBe(0.6, 0.05);
    }

    [Fact]
    public void GivenAnyUnitTextBesideAKnownUcumCode_WhenLearned_ThenItIsNeitherAVariantNorUnclassified()
    {
        // Arrange: glucose results label their mg/dL code in words.
        EffectiveModel model = EngineRuns.GoldenModel;
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, 100);
        List<CorpusRecord> records = [.. Records(writer, ResourceKind.LabObservation, (_, resource) =>
        {
            if ((string)resource["code"]!["coding"]![0]!["code"]! == "2345-7" && resource["valueQuantity"] is { } quantity)
            {
                quantity["unit"] = "milligrams per deciliter";
            }
        })];

        // Act
        JsonObject learned = Learn(model, records);

        // Assert
        ((double)learned["messiness"]!["faults"]!["UnitVariant"]!["LabObservation"]!).ShouldBe(0);
        Unclassified(learned).ShouldBeEmpty();
    }

    [Fact]
    public void GivenACorpusBeyondTheDuplicateIndexCeiling_WhenLearned_ThenItFailsNamingTheCeiling()
    {
        // Arrange
        EffectiveModel model = EngineRuns.GoldenModel;
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, 20);
        var learner = new ModelLearner(KindMap.ForEngine(model), new LearnOptions { MaxDuplicateIndexEntries = 100 }, model.Model);

        // Act
        var exception = Should.Throw<InvalidDataException>(() =>
        {
            foreach (CorpusRecord record in Records(writer, ResourceKind.Patient, (_, _) => { }))
            {
                learner.Observe(record);
            }
        });

        // Assert
        exception.Message.ShouldContain("ceiling of 100 entries");
        exception.Message.ShouldContain("--max-duplicate-index");
    }

    [Fact]
    public void GivenAFaultOnTooFewPatients_WhenLearned_ThenItsRateIsSuppressed()
    {
        // Arrange: two patients' first lab result each is corrected; the generated corpus holds 100 patients.
        EffectiveModel model = EngineRuns.GoldenModel;
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, 100);
        HashSet<string> corrected = [];
        List<CorpusRecord> records = [.. Records(writer, ResourceKind.LabObservation, (_, resource) =>
        {
            string patient = (string)resource["subject"]!["reference"]!;
            if (corrected.Count < 2 && corrected.Add(patient))
            {
                resource["status"] = "corrected";
            }
        })];

        // Act
        JsonObject learned = Learn(model, records);

        // Assert
        learned["messiness"]!["faults"]!["CorrectedStatus"]!["LabObservation"].ShouldBeNull();
        ((double)learned["messiness"]!["faults"]!["BoilerplateNarrative"]!["LabObservation"]!).ShouldBe(0);
        ((long)learned["support"]!["messiness"]!["suppressedCells"]!).ShouldBeGreaterThanOrEqualTo(1);
        learned["support"]!["messiness"]!["cells"]!["$.messiness.faults.CorrectedStatus.LabObservation"].ShouldBeNull();
    }

    [Fact]
    public void GivenCancelledResults_WhenLearned_ThenTheyAreNoTrialsOfACorrection()
    {
        // Arrange: every fifth lab result of a run was never performed.
        EffectiveModel model = EngineRuns.GoldenModel;
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, 60);
        int performed = 0;
        List<CorpusRecord> records = [.. Records(writer, ResourceKind.LabObservation, (line, resource) =>
        {
            resource["status"] = line % 5 == 0 ? "cancelled" : "final";
            performed += line % 5 == 0 ? 0 : 1;
        })];

        // Act
        JsonObject learned = Learn(model, records);

        // Assert
        Trials(learned, "CorrectedStatus", "LabObservation").ShouldBe(performed);
        Trials(learned, "BoilerplateNarrative", "LabObservation").ShouldBeGreaterThan(performed);
        Unclassified(learned).ShouldBeEmpty();
    }

    [Fact]
    public void GivenANarrativeOnEveryRecordOfAKind_WhenLearned_ThenItIsTheKindsShapeWhileARareOneElsewhereIsUnclassified()
    {
        // Arrange: compound Medications carry a narrative by shape; one ED vital sign carrying one is an oddity.
        EffectiveModel model = EngineRuns.GoldenModel;
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, 100);
        writer.Get(ResourceKind.CompoundMedication).ShouldNotBeEmpty();
        List<CorpusRecord> records = [.. Records(writer, ResourceKind.EdVitalSignsObservation, (line, resource) =>
        {
            if (line == 3)
            {
                resource["text"] = new JsonObject { ["status"] = "generated", ["div"] = "<div xmlns=\"http://www.w3.org/1999/xhtml\"><p>x</p></div>" };
            }
        })];

        // Act
        JsonObject learned = Learn(model, records);

        // Assert
        Unclassified(learned).ShouldBe([("EdVitalSignsObservation.text", 1L)]);
    }

    private static EffectiveModel Model(string name) => name switch
    {
        "default" => VerifierSamples.Patched(ModelLoader.LoadDefault(), ThinDefault),
        _ => EngineRuns.FaultGoldenModel,
    };

    private static double Rate(EffectiveModel model, FaultKind fault, ResourceKind kind) =>
        model.Model.Messiness.Faults.GetValueOrDefault(fault.ToString())?.GetValueOrDefault(ResourceKinds.Get(kind).Name) ?? 0;

    private static long Trials(JsonObject learned, string fault, string kind) =>
        (long)learned["support"]!["messiness"]!["cells"]![$"$.messiness.faults.{fault}.{kind}"]!["records"]!;

    private static (string Path, long Count)[] Unclassified(JsonObject learned) =>
        [.. learned["support"]!["messiness"]!["unclassified"]!.AsObject().Select(entry => (entry.Key, (long)entry.Value!))];

    // Every record of every kind as a corpus line, the lines of kind edited first (by 1-based line number).
    private static IEnumerable<CorpusRecord> Records(InMemoryResourceWriter writer, ResourceKind edited, Action<int, JsonObject> edit) =>
        ResourceKinds.All.SelectMany(info => writer.Get(info.Kind).Select((json, index) =>
        {
            if (info.Kind != edited)
            {
                return new CorpusRecord($"{info.PathSegment}.ndjson", index + 1, json);
            }

            JsonObject resource = JsonNode.Parse(json)!.AsObject();
            edit(index + 1, resource);
            return new CorpusRecord($"{info.PathSegment}.ndjson", index + 1, Encoding.UTF8.GetBytes(resource.ToJsonString()));
        }));

    private static JsonObject Learn(EffectiveModel model, IEnumerable<CorpusRecord> records, LearnOptions? options = null)
    {
        var learner = new ModelLearner(KindMap.ForEngine(model), options ?? new LearnOptions(), model.Model);
        foreach (CorpusRecord record in records)
        {
            learner.Observe(record);
        }

        return learner.CompleteExact();
    }
}
