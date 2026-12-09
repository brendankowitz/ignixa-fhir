// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.DataQuality;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

/// <summary>
/// Overlays over the shipped default model: who they select, what their patch and episodes change, and that everyone
/// else is generated exactly as without them.
/// </summary>
public class OverlayTests
{
    private const ulong Seed = 42;
    private const string SepticIcu = "septic-icu";
    private const string Lactate = "2524-7";

    // Charting thinned (and messiness off) where a test looks at other kinds: the cli layer applies after overlays, so it also
    // overrides septic-icu's chart density, which only the chart density test needs.
    private const string FastClean = """{"volumes":{"chart":{"density":0.02},"output":{"density":0.1}},"messiness":{"scale":0}}""";
    private const string Fast = """{"volumes":{"chart":{"density":0.02},"output":{"density":0.1}}}""";

    private static readonly Lazy<OverlaySelector> FastCleanSeptic = new(() => Selector(FastClean, SepticIcu));

    [Fact]
    public void GivenSepticIcu_WhenSelectingTwentyThousandPatients_ThenFifteenPercentOfIcuPatientsAndNoneWithoutIcu()
    {
        // Arrange
        OverlaySelector selector = Selector(tail: null, SepticIcu);
        var sampler = new SkeletonSampler(selector.Base);
        int icuPatients = 0;
        int selectedIcu = 0;
        int selectedWithoutIcu = 0;

        // Act
        for (long i = 0; i < 20_000; i++)
        {
            PatientSkeleton skeleton = sampler.Sample(Seed, i);
            bool hasIcu = skeleton.Stays.Any(stay => stay.IcuStartEpoch is not null);
            bool selected = selector.Select(Seed, skeleton) != 0;
            icuPatients += hasIcu ? 1 : 0;
            selectedIcu += hasIcu && selected ? 1 : 0;
            selectedWithoutIcu += !hasIcu && selected ? 1 : 0;
        }

        // Assert
        icuPatients.ShouldBeGreaterThan(5_000);
        ((double)selectedIcu / icuPatients).ShouldBe(0.15, 0.02);
        selectedWithoutIcu.ShouldBe(0);
    }

    [Fact]
    public void GivenSepticIcu_WhenAffectedPatientsGenerated_ThenIcuChartCountIsOnePointFourTimesTheBaseRun()
    {
        // Arrange: full density, so the overlay's chart density applies; the skeleton is the base run's, so stays match.
        OverlaySelector selector = Selector(tail: null, SepticIcu);
        long[] affected = Affected(selector, count: 6);
        CohortEngine baseEngine = CohortEngine.Create(selector.Base, new EngineOptions(Seed));
        CohortEngine overlayEngine = CohortEngine.Create(selector, new EngineOptions(Seed));
        long baseCharts = 0;
        long overlayCharts = 0;

        // Act
        foreach (long patient in affected)
        {
            var before = new NullResourceWriter();
            var after = new NullResourceWriter();
            baseEngine.GeneratePatient(patient, before);
            overlayEngine.GeneratePatient(patient, after);
            baseCharts += before.Resources(ResourceKind.IcuChartObservation);
            overlayCharts += after.Resources(ResourceKind.IcuChartObservation);
        }

        // Assert
        baseCharts.ShouldBeGreaterThan(0);
        ((double)overlayCharts / baseCharts).ShouldBe(1.4, 0.14);
    }

    [Fact]
    public void GivenSepticIcu_WhenAffectedPatientsGenerated_ThenSepsisConditionRecordedAtEachIcuStartOnTheStaysHospitalEncounter()
    {
        // Arrange
        OverlaySelector selector = FastCleanSeptic.Value;
        var sampler = new SkeletonSampler(selector.Base);
        CohortEngine engine = CohortEngine.Create(selector, new EngineOptions(Seed));
        int recorded = 0;

        foreach (long patient in Affected(selector, count: 10))
        {
            PatientSkeleton skeleton = sampler.Sample(Seed, patient);
            var writer = new InMemoryResourceWriter();

            // Act
            engine.GeneratePatient(patient, writer);

            // Assert: each ICU stay's hospital encounter records A41.9 exactly once, at ICU start unless its drawn diagnoses already
            // hold the code (then the episode adds nothing).
            List<JsonObject> conditions = [.. EngineRuns.Parse(writer, ResourceKind.HospitalCondition)];
            int episodeLines = conditions.Count(c => c["recordedDate"] is not null);
            int icuStays = 0;
            foreach (StaySkeleton stay in skeleton.Stays.Where(stay => stay.IcuStartEpoch is not null))
            {
                icuStays++;
                string encounter = $"Encounter/{ResourceIds.Derive(Seed, ResourceKind.HospitalEncounter, patient, EncountersProvider.StayKey(stay.Ordinal))}";
                JsonObject sepsis = conditions.Single(c => (string)c["encounter"]!["reference"]! == encounter && Code(c) == "A41.9");
                ((string)sepsis["subject"]!["reference"]!).ShouldBe($"Patient/{CohortEngine.PatientId(Seed, patient)}");
                if (sepsis["recordedDate"] is { } recordedDate)
                {
                    recorded++;
                    ((string)recordedDate!).ShouldBe(Instant(stay.IcuStartEpoch!.Value));
                    ((string)sepsis["code"]!["coding"]![0]!["display"]!).ShouldBe("Sepsis, unspecified organism");
                }
            }

            episodeLines.ShouldBeLessThanOrEqualTo(icuStays);
        }

        recorded.ShouldBeGreaterThan(5);
    }

    [Fact]
    public void GivenEpisodeCodesTheEncounterAlreadyRecords_WhenGenerated_ThenEveryCodeStaysDistinctWithinItsEncounter()
    {
        // Arrange: A41.9 outweighs every other diagnosis, so almost every stay draws it; I10 is forced twice by two episodes.
        string tail = Merge(FastClean, """{"items":{"diagnosis":{"A41.9":{"weight":100000}}}}""");
        ModelLayer cli = Layer(tail);
        Overlay overlay = Parse(
            """{"name":"x","applies":{"fraction":1},"episodes":[{"at":"admit","condition":"A41.9"},{"at":"admit","condition":"I10"},{"at":"admit","condition":"I10"}]}""");
        OverlaySelector selector = OverlaySelector.Create(ModelLoader.Load([ModelLoader.ReadDefaultLayer(), cli]), [overlay], cli);
        var writer = new InMemoryResourceWriter();

        // Act
        CohortEngine engine = CohortEngine.Create(selector, new EngineOptions(Seed));
        for (long patient = 0; patient < 20; patient++)
        {
            engine.GeneratePatient(patient, writer);
        }

        // Assert
        List<JsonObject> conditions = [.. EngineRuns.Parse(writer, ResourceKind.HospitalCondition)];
        foreach (IGrouping<string, JsonObject> encounter in conditions.GroupBy(c => (string)c["encounter"]!["reference"]!))
        {
            encounter.Select(Code).ShouldBeUnique(encounter.Key);
            encounter.Count(c => Code(c) == "A41.9").ShouldBe(1);
            encounter.Count(c => Code(c) == "I10").ShouldBe(1);
        }

        int encounters = EngineRuns.Parse(writer, ResourceKind.HospitalEncounter).Count();
        conditions.Count(c => Code(c) == "A41.9" && c["recordedDate"] is not null).ShouldBeLessThan(encounters / 2);
        conditions.Count(c => Code(c) == "I10" && c["recordedDate"] is not null).ShouldBeGreaterThan(0);
    }

    [Theory]
    [InlineData("independent")]
    [InlineData("correlated")]
    public void GivenSepticIcu_WhenAffectedPatientsGenerated_ThenLactatePeaksAtTwoAndAHalfTimesItsBaselineAfterIcuStart(string fidelity)
    {
        // Arrange: the same observation (same id) with and without the overlay; the overlay only rescales its value.
        OverlaySelector selector = Selector(Merge(FastClean, LabFidelity(fidelity)), SepticIcu);
        var sampler = new SkeletonSampler(selector.Base);
        CohortEngine baseEngine = CohortEngine.Create(selector.Base, new EngineOptions(Seed));
        CohortEngine overlayEngine = CohortEngine.Create(selector, new EngineOptions(Seed));
        List<double> plateau = [];
        List<double> beforeAnchor = [];

        // Act
        foreach (long patient in Affected(selector, count: 40))
        {
            PatientSkeleton skeleton = sampler.Sample(Seed, patient);
            Dictionary<string, (double Value, long Effective)> baseline = Lactates(baseEngine, patient);
            foreach ((string id, (double value, long effective)) in Lactates(overlayEngine, patient))
            {
                (double baseValue, long baseEffective) = baseline[id];
                baseEffective.ShouldBe(effective);
                StaySkeleton stay = skeleton.Stays.Single(s => s.AdmitEpoch <= effective && effective <= s.DischargeEpoch);
                if (stay.IcuStartEpoch is not { } icuStart || effective < icuStart)
                {
                    beforeAnchor.Add(value / baseValue);
                }
                else if (effective >= icuStart + (6 * 3600))
                {
                    plateau.Add(value / baseValue);
                }
            }
        }

        // Assert
        plateau.Count.ShouldBeGreaterThan(20);
        Median(plateau).ShouldBe(2.5, 0.3);
        plateau.Max().ShouldBe(2.5, 0.3);
        beforeAnchor.ShouldAllBe(ratio => ratio == 1);
    }

    [Fact]
    public void GivenSepticIcu_WhenGenerated_ThenUnaffectedPatientsEqualTheBaseRunByteForByteAndAffectedOnesDiffer()
    {
        // Arrange
        OverlaySelector selector = Selector(Fast, SepticIcu);
        var sampler = new SkeletonSampler(selector.Base);
        string[] baseRun = EngineRuns.PerPatient(selector.Base, Seed, 0..80);
        string[] overlayRun = PerPatient(selector, 0..80);
        int unaffected = 0;
        int affected = 0;

        // Act / Assert
        for (int i = 0; i < baseRun.Length; i++)
        {
            if (selector.Select(Seed, sampler.Sample(Seed, i)) == 0)
            {
                unaffected++;
                overlayRun[i].ShouldBe(baseRun[i], $"patient {i}");
            }
            else
            {
                affected++;
                overlayRun[i].ShouldNotBe(baseRun[i], $"patient {i}");
            }
        }

        unaffected.ShouldBeGreaterThan(40);
        affected.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenOverlays_WhenPatientsGeneratedAloneOrOutOfOrder_ThenEachEqualsItsRunOutput()
    {
        // Arrange
        OverlaySelector selector = Selector(Fast, "icu-heavy", SepticIcu);
        string[] run = PerPatient(selector, 0..16);

        // Act
        string[] again = PerPatient(selector, 0..16);
        string[] alone = [.. Enumerable.Range(0, 16).Reverse().Select(i => PerPatient(selector, i..(i + 1))[0]).Reverse()];

        // Assert
        again.ShouldBe(run);
        alone.ShouldBe(run);
    }

    [Fact]
    public void GivenOverlaysOn_WhenAffectedPatientsGenerated_ThenEveryEpisodeResourceIsValidR4AndNoReferenceDangles()
    {
        // Arrange: default messiness, so episodes meet faults as every other resource does.
        OverlaySelector selector = Selector(Fast, "icu-heavy", SepticIcu, "older-adult-renal");
        CohortEngine engine = CohortEngine.Create(selector, new EngineOptions(Seed));
        var writer = new InMemoryResourceWriter();
        engine.GenerateReference(0, writer);

        // Act
        foreach (long patient in Affected(selector, count: 12))
        {
            engine.GeneratePatient(patient, writer);
        }

        // Assert
        ReferenceCensus.Dangling(writer).ShouldBeEmpty();
        List<string> errors = [];
        foreach (ResourceKind kind in (ResourceKind[])[ResourceKind.HospitalCondition, ResourceKind.LabObservation, ResourceKind.IcuChartObservation])
        {
            foreach (byte[] resource in writer.Get(kind).Take(400))
            {
                errors.AddRange(R4Validator.Errors(resource));
            }
        }

        errors.ShouldBeEmpty();
        EngineRuns.Parse(writer, ResourceKind.HospitalCondition).Count(c => c["recordedDate"] is not null).ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenSepticIcuAlone_WhenSelectingWithAnotherOverlayFirst_ThenItsSelectionIsUnchanged()
    {
        // Arrange
        OverlaySelector alone = Selector(tail: null, SepticIcu);
        OverlaySelector withOther = Selector(tail: null, "icu-heavy", SepticIcu);
        var sampler = new SkeletonSampler(alone.Base);

        // Act
        bool[] selectedAlone = [.. Enumerable.Range(0, 2_000).Select(i => alone.Select(Seed, sampler.Sample(Seed, i)) == 1)];
        bool[] selectedWithOther = [.. Enumerable.Range(0, 2_000).Select(i => (withOther.Select(Seed, sampler.Sample(Seed, i)) & 2) != 0)];

        // Assert
        selectedWithOther.ShouldBe(selectedAlone);
    }

    [Fact]
    public void GivenTwoOverlaysAndCliLayer_WhenCombined_ThenPatchesApplyInOverlayOrderAndTheCliLayerWins()
    {
        // Arrange
        Overlay first = Parse("""{"name":"a","applies":{"fraction":1},"patch":{"volumes":{"chart":{"density":2},"lab":{"density":3}}}}""");
        Overlay second = Parse("""{"name":"b","applies":{"fraction":1},"patch":{"volumes":{"chart":{"density":1.4}}}}""");
        ModelLayer cli = Layer("""{"volumes":{"lab":{"density":0.5}}}""");
        EffectiveModel baseModel = ModelLoader.Load([ModelLoader.ReadDefaultLayer(), cli]);

        // Act
        OverlaySelector selector = OverlaySelector.Create(baseModel, [first, second], cli);

        // Assert
        selector.ModelFor(0).ShouldBeSameAs(baseModel);
        selector.ModelFor(1).Model.Volumes.Chart!.Density.ShouldBe(2);
        selector.ModelFor(3).Model.Volumes.Chart!.Density.ShouldBe(1.4);
        selector.ModelFor(3).Model.Volumes.Lab!.Density.ShouldBe(0.5);
    }

    [Fact]
    public void GivenNoOverlays_WhenHashed_ThenTheBaseModelHashAndWithOverlaysADifferentStableHash()
    {
        // Arrange
        EffectiveModel baseModel = ModelLoader.LoadDefault();
        Overlay overlay = Overlay.LoadEmbedded(SepticIcu);
        Overlay reordered = Overlay.FromDocument((JsonObject)JsonNode.Parse(Reversed(overlay.Document).ToJsonString())!);

        // Act
        string none = OverlaySelector.Create(baseModel, [], tail: null).Hash;
        string with = OverlaySelector.Create(baseModel, [overlay], tail: null).Hash;
        string withReordered = OverlaySelector.Create(baseModel, [reordered], tail: null).Hash;

        // Assert
        none.ShouldBe(baseModel.Hash);
        with.ShouldNotBe(baseModel.Hash);
        withReordered.ShouldBe(with);
    }

    [Fact]
    public void GivenEmbeddedOverlays_WhenListed_ThenEachLoadsAndAppliesOverTheDefaultModel()
    {
        // Act
        IReadOnlyList<string> names = Overlay.EmbeddedNames;

        // Assert
        names.ShouldBe(["icu-heavy", "older-adult-renal", "septic-icu"]);
        Should.NotThrow(() => OverlaySelector.Create(ModelLoader.LoadDefault(), [.. names.Select(Overlay.LoadEmbedded)], tail: null));
    }

    [Fact]
    public void GivenUnknownEmbeddedName_WhenLoaded_ThenErrorListsTheEmbeddedOverlays() =>
        Should.Throw<ArgumentException>(() => Overlay.LoadEmbedded("pediatric-shift")).Message.ShouldContain("septic-icu");

    [Fact]
    public void GivenUnknownWhenKey_WhenParsed_ThenErrorAtAppliesWhenKey() =>
        Errors("""{"name":"x","applies":{"fraction":0.5,"when":{"ward":true}}}""").ShouldContain(e => e.JsonPath == "$.applies.when.ward");

    [Theory]
    [InlineData("""{"applies":{"fraction":0.5}}""", "$.name")]
    [InlineData("""{"name":"Septic ICU","applies":{"fraction":0.5}}""", "$.name")]
    [InlineData("""{"name":"x"}""", "$.applies")]
    [InlineData("""{"name":"x","applies":{"fraction":1.5}}""", "$.applies.fraction")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5,"when":{"age.min":60,"age.max":40}}}""", "$.applies.when['age.max']")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5,"when":{"encounter.hasIcu":"yes"}}}""", "$.applies.when['encounter.hasIcu']")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5},"bogus":1}""", "$.bogus")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5},"patch":{"population":{"deceasedShare":0.5}}}""", "$.patch.population")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5},"patch":{"topology":{"icuShare":0.9}}}""", "$.patch.topology")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5},"patch":{"items":{"drug":{}}}}""", "$.patch.items.drug")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5},"episodes":[{"at":"discharge","condition":"A41.9"}]}""", "$.episodes[0].at")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5},"episodes":[{"at":"admit","condition":"A41.9","labs":[{"item":"2524-7","trajectory":"zigzag","peakRatio":2}]}]}""", "$.episodes[0].labs[0].trajectory")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5},"episodes":[{"at":"admit","condition":"A41.9","labs":[{"item":"2524-7","trajectory":"rise-then-fall","peakRatio":0}]}]}""", "$.episodes[0].labs[0].peakRatio")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5},"episodes":[{"at":"admit","condition":"A41.9","labs":[{"item":"2524-7","trajectory":"fall-then-recover","peakRatio":2}]}]}""", "$.episodes[0].labs[0].peakRatio")]
    public void GivenInvalidOverlay_WhenParsed_ThenErrorAtPath(string json, string path) =>
        Errors(json).ShouldContain(e => e.JsonPath == path);

    [Theory]
    [InlineData("""{"name":"x","applies":{"fraction":0.5},"episodes":[{"at":"admit","condition":"A41.9","labs":[{"item":"0000-0","trajectory":"rise-then-fall","peakRatio":2}]}]}""", "$.episodes[0].labs[0].item")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5},"episodes":[{"at":"admit","condition":"Z99.99"}]}""", "$.episodes[0].condition")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5,"when":{"losBin":"forever"}}}""", "$.applies.when.losBin")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5},"patch":{"volumes":{"lab":{"density":-1}}}}""", "$.volumes.lab.density")]
    public void GivenOverlayInconsistentWithTheModel_WhenSelectorCreated_ThenErrorAtPath(string json, string path) =>
        Should.Throw<ModelValidationException>(() => OverlaySelector.Create(ModelLoader.LoadDefault(), [Parse(json)], tail: null))
            .Errors.ShouldContain(e => e.JsonPath == path);

    [Fact]
    public void GivenConditionOutsideTheCatalogWithDisplay_WhenSelectorCreated_ThenAccepted() =>
        Should.NotThrow(() => OverlaySelector.Create(
            ModelLoader.LoadDefault(),
            [Parse("""{"name":"x","applies":{"fraction":0.5},"episodes":[{"at":"admit","condition":"Z99.89","display":"Dependence on other enabling machines"}]}""")],
            tail: null));

    [Fact]
    public void GivenDuplicateNames_WhenSelectorCreated_ThenRejected() =>
        Should.Throw<ModelValidationException>(() => OverlaySelector.Create(
            ModelLoader.LoadDefault(), [Overlay.LoadEmbedded(SepticIcu), Overlay.LoadEmbedded(SepticIcu)], tail: null))
            .Message.ShouldContain(SepticIcu);

    [Theory]
    [InlineData("rise-then-plateau", 0, 1)]
    [InlineData("rise-then-plateau", 3, 1.75)]
    [InlineData("rise-then-plateau", 6, 2.5)]
    [InlineData("rise-then-plateau", 500, 2.5)]
    [InlineData("rise-then-fall", -1, 1)]
    [InlineData("rise-then-fall", 6, 2.5)]
    [InlineData("rise-then-fall", 27, 1.75)]
    [InlineData("rise-then-fall", 48, 1)]
    [InlineData("rise-then-fall", 100, 1)]
    public void GivenTrajectory_WhenEvaluatedHoursAfterTheAnchor_ThenPiecewiseLinearFactor(string trajectory, double hours, double factor)
    {
        // Arrange
        Overlay overlay = Parse(
            $$"""{"name":"x","applies":{"fraction":1},"episodes":[{"at":"admit","condition":"A41.9","labs":[{"item":"2524-7","trajectory":"{{trajectory}}","peakRatio":2.5}]}]}""");

        // Act
        double actual = overlay.Episodes[0].Labs[0].Factor((long)(hours * 3600));

        // Assert
        actual.ShouldBe(factor, 1e-12);
    }

    [Fact]
    public void GivenFallThenRecover_WhenEvaluatedAtTheTrough_ThenThePeakRatio() =>
        Parse("""{"name":"x","applies":{"fraction":1},"episodes":[{"at":"admit","condition":"A41.9","labs":[{"item":"2524-7","trajectory":"fall-then-recover","peakRatio":0.5}]}]}""")
            .Episodes[0].Labs[0].Factor(6 * 3600).ShouldBe(0.5, 1e-12);

    [Theory]
    [InlineData(SepticIcu, "independent", Lactate)]
    [InlineData(SepticIcu, "correlated", Lactate)]
    [InlineData("older-adult-renal", "independent", "2160-0,3094-0")]
    [InlineData("older-adult-renal", "correlated", "2160-0,3094-0")]
    public void GivenSelectedPatients_WhenGeneratedWithAndWithoutTheOverlay_ThenOnlyThePatchedItemsAndEpisodeConditionsDiffer(
        string overlay, string fidelity, string changedCodes)
    {
        // Arrange: default messiness, so fault decisions are part of what must not move (guarantee 5 for selected patients).
        string[] changed = changedCodes.Split(',');
        OverlaySelector selector = Selector(Merge(Fast, LabFidelity(fidelity)), overlay);
        CohortEngine baseEngine = CohortEngine.Create(selector.Base, new EngineOptions(Seed));
        CohortEngine overlayEngine = CohortEngine.Create(selector, new EngineOptions(Seed));
        int differingLabs = 0;
        int episodeConditions = 0;

        foreach (long patient in Affected(selector, count: 8))
        {
            var before = new InMemoryResourceWriter();
            var after = new InMemoryResourceWriter();

            // Act
            baseEngine.GeneratePatient(patient, before);
            overlayEngine.GeneratePatient(patient, after);

            // Assert
            foreach (ResourceKindInfo kind in ResourceKinds.All)
            {
                string[] baseLines = Lines(before, kind.Kind);
                string[] overlayLines = Lines(after, kind.Kind);
                if (kind.Kind == ResourceKind.LabObservation)
                {
                    overlayLines.Length.ShouldBe(baseLines.Length);
                    for (int i = 0; i < baseLines.Length; i++)
                    {
                        if (!string.Equals(overlayLines[i], baseLines[i], StringComparison.Ordinal))
                        {
                            differingLabs++;
                            JsonObject observation = (JsonObject)JsonNode.Parse(overlayLines[i])!;
                            ((string)observation["id"]!).ShouldBe((string)JsonNode.Parse(baseLines[i])!["id"]!);
                            Code(observation).ShouldBeOneOf(changed);
                        }
                    }
                }
                else if (kind.Kind == ResourceKind.HospitalCondition)
                {
                    episodeConditions += overlayLines.Count(line => line.Contains("\"recordedDate\"", StringComparison.Ordinal));
                    overlayLines.Where(line => !line.Contains("\"recordedDate\"", StringComparison.Ordinal)).ShouldBe(baseLines, $"patient {patient}");
                }
                else
                {
                    overlayLines.ShouldBe(baseLines, $"{kind.Name} of patient {patient}");
                }
            }
        }

        differingLabs.ShouldBeGreaterThan(0);
        (episodeConditions > 0).ShouldBe(overlay == SepticIcu);
    }

    [Fact]
    public void GivenAmplifiedMessiness_WhenLactateValuesAreFaulted_ThenTheWrittenValueIsTheBaseRunsNotRescaled()
    {
        // Arrange: sentinel and implausible readings replace the value; the episode must not rescale them.
        OverlaySelector selector = Selector(Merge(Fast, """{"messiness":{"scale":100}}"""), SepticIcu);
        var sampler = new SkeletonSampler(selector.Base);
        CohortEngine baseEngine = CohortEngine.Create(selector.Base, new EngineOptions(Seed));
        CohortEngine overlayEngine = CohortEngine.Create(selector, new EngineOptions(Seed));
        int compared = 0;

        foreach (long patient in Affected(selector, count: 30))
        {
            PatientSkeleton skeleton = sampler.Sample(Seed, patient);
            var ledger = new RecordingFaultLedger();
            var before = new InMemoryResourceWriter();
            var after = new InMemoryResourceWriter();

            // Act
            baseEngine.GeneratePatient(patient, before);
            overlayEngine.GeneratePatient(patient, after, ledger);

            // Assert
            HashSet<string> replaced =
            [
                .. ledger.Records
                    .Where(r => r.Kind == ResourceKind.LabObservation && r.Fault is FaultKind.SentinelValue or FaultKind.ImplausibleValue)
                    .Select(r => r.ResourceId),
            ];
            Dictionary<string, JsonObject> baseById = EngineRuns.Parse(before, ResourceKind.LabObservation).ToDictionary(o => (string)o["id"]!);
            foreach (JsonObject observation in EngineRuns.Parse(after, ResourceKind.LabObservation))
            {
                string id = (string)observation["id"]!;
                string effective = (string)observation["effectiveDateTime"]!;
                if (Code(observation) != Lactate || !replaced.Contains(id) || effective.Length <= 10 || !observation.ContainsKey("valueQuantity"))
                {
                    continue;
                }

                long at = DateTimeOffset.Parse(effective, CultureInfo.InvariantCulture).ToUnixTimeSeconds();
                StaySkeleton stay = skeleton.Stays.Single(s => s.AdmitEpoch <= at && at <= s.DischargeEpoch);
                if (stay.IcuStartEpoch is { } icuStart && at >= icuStart + EpisodeLab.PeakSeconds)
                {
                    compared++;
                    observation["valueQuantity"]!["value"]!.ToJsonString().ShouldBe(baseById[id]["valueQuantity"]!["value"]!.ToJsonString());
                }
            }
        }

        compared.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenSevenOverlays_WhenSelectorCreated_ThenRejectedWithTheCap()
    {
        // Arrange
        Overlay[] overlays = [.. Enumerable.Range(0, 7).Select(i => Parse($$$"""{"name":"o{{{i}}}","applies":{"fraction":0.5}}"""))];

        // Act
        ModelValidationException exception = Should.Throw<ModelValidationException>(
            () => OverlaySelector.Create(ModelLoader.LoadDefault(), overlays, tail: null));

        // Assert
        exception.Errors.ShouldHaveSingleItem().Message.ShouldContain($"at most {OverlaySelector.MaxOverlays} overlays; 7 were given");
    }

    [Fact]
    public void GivenAnItemThatOverflowsOnlyUnderAnEpisodeTrajectory_WhenSelectorCreated_ThenRejectedNamingTheOverlayAndTheItem()
    {
        // Arrange: lactate constant 4 at 18 decimals fits a scaled 64-bit integer (4·10^18), but the septic plateau's 2.5
        // makes it 10, which does not (10^19). Unrating ImplausibleValue on labs keeps its reading (40) out of the way.
        const string Tail = """{"items":{"lab":{"2524-7":{"decimals":18,"values":{"family":"const","value":4,"knots":null}}}},"messiness":{"faults":{"ImplausibleValue":{"LabObservation":0}}}}""";

        // Act
        ModelValidationException exception = Should.Throw<ModelValidationException>(() => Selector(Tail, SepticIcu));

        // Assert
        ModelError error = exception.Errors.ShouldHaveSingleItem();
        error.JsonPath.ShouldBe(ModelPath.Property("$.items.lab", "2524-7") + ".values");
        error.Message.ShouldContain(SepticIcu);
        error.Message.ShouldContain("18 decimals");
    }

    [Fact]
    public void GivenAnItemThatFitsAtTheTrajectoryPeak_WhenSelectorCreated_ThenAccepted() =>
        Should.NotThrow(() => Selector("""{"items":{"lab":{"2524-7":{"decimals":17,"values":{"family":"const","value":4,"knots":null}}}}}""", SepticIcu));

    [Theory]
    [InlineData("""{"name":"x","applies":{"fraction":0.5},"patch":{"items":null}}""")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5},"patch":{"items":[]}}""")]
    [InlineData("""{"name":"x","applies":{"fraction":0.5},"patch":{"items":1}}""")]
    public void GivenPatchReplacingItemsWholesale_WhenParsed_ThenErrorAtPatchItems(string json) =>
        Errors(json).ShouldContain(e => e.JsonPath == "$.patch.items");

    private static OverlaySelector Selector(string? tail, params string[] overlays)
    {
        ModelLayer? cli = tail is null ? null : Layer(tail);
        EffectiveModel baseModel = ModelLoader.Load(cli is null ? [ModelLoader.ReadDefaultLayer()] : [ModelLoader.ReadDefaultLayer(), cli]);
        return OverlaySelector.Create(baseModel, [.. overlays.Select(Overlay.LoadEmbedded)], cli);
    }

    private static ModelLayer Layer(string json) => new("cli", (JsonObject)JsonNode.Parse(json)!);

    private static string Merge(string first, string second) =>
        JsonMergePatch.Apply((JsonObject)JsonNode.Parse(first)!, (JsonObject)JsonNode.Parse(second)!).ToJsonString();

    private static string LabFidelity(string tier) => $$$"""{"fidelity":{"labs":"{{{tier}}}"}}""";

    private static string Code(JsonObject resource) => (string)resource["code"]!["coding"]![0]!["code"]!;

    private static string[] Lines(InMemoryResourceWriter writer, ResourceKind kind) => [.. writer.Get(kind).Select(Encoding.UTF8.GetString)];

    private static Overlay Parse(string json) => Overlay.Parse(Encoding.UTF8.GetBytes(json));

    private static IReadOnlyList<ModelError> Errors(string json) =>
        Should.Throw<ModelValidationException>(() => Parse(json)).Errors;

    /// <summary>The first <paramref name="count"/> patients some overlay selects.</summary>
    private static long[] Affected(OverlaySelector selector, int count)
    {
        var sampler = new SkeletonSampler(selector.Base);
        List<long> affected = [];
        for (long i = 0; affected.Count < count; i++)
        {
            if (selector.Select(Seed, sampler.Sample(Seed, i)) != 0)
            {
                affected.Add(i);
            }
        }

        return [.. affected];
    }

    private static string[] PerPatient(OverlaySelector selector, Range patients)
    {
        (int offset, int length) = patients.GetOffsetAndLength(int.MaxValue);
        CohortEngine engine = CohortEngine.Create(selector, new EngineOptions(Seed));
        var output = new string[length];
        for (int i = 0; i < length; i++)
        {
            var writer = new InMemoryResourceWriter();
            engine.GeneratePatient(offset + i, writer);
            output[i] = EngineRuns.Render(writer);
        }

        return output;
    }

    private static Dictionary<string, (double Value, long Effective)> Lactates(CohortEngine engine, long patient)
    {
        var writer = new InMemoryResourceWriter();
        engine.GeneratePatient(patient, writer);
        return EngineRuns.Parse(writer, ResourceKind.LabObservation)
            .Where(o => (string)o["code"]!["coding"]![0]!["code"]! == Lactate && o.ContainsKey("valueQuantity"))
            .ToDictionary(
                o => (string)o["id"]!,
                o => ((double)o["valueQuantity"]!["value"]!, DateTimeOffset.Parse((string)o["effectiveDateTime"]!, CultureInfo.InvariantCulture).ToUnixTimeSeconds()));
    }

    private static string Instant(long epochSeconds)
    {
        Span<byte> buffer = stackalloc byte[IsoInstantWriter.SecondLength];
        int written = IsoInstantWriter.Write(epochSeconds, TimePrecision.Second, buffer);
        return Encoding.ASCII.GetString(buffer[..written]);
    }

    private static double Median(List<double> values)
    {
        double[] sorted = [.. values.Order()];
        return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2;
    }

    private static JsonObject Reversed(JsonObject document)
    {
        JsonObject reversed = [];
        foreach ((string name, JsonNode? value) in document.Reverse())
        {
            reversed[name] = value is JsonObject child ? Reversed(child) : value?.DeepClone();
        }

        return reversed;
    }
}
