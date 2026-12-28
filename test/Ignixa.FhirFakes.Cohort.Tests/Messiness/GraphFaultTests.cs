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
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.DataQuality;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Messiness;

/// <summary>
/// Graph faults drop an optional element or add a resource: a dropped discharge disposition, an exact duplicate (the same
/// content and identifier under a derived id), a duplicate identifier (the identifier reused by a re-drawn result), a
/// corrected status and a boilerplate narrative. Each keeps the output R4-valid and referentially complete, is recorded
/// once per resource it shows in, and never shifts another resource.
/// </summary>
public class GraphFaultTests
{
    private const ulong Seed = 42;
    private const int Patients = 40;

    // Two-sided 99.9% normal quantile: the default-model check makes one comparison per rated fault and kind.
    private const double Z999 = 3.2905;

    private const string Narrative =
        "<div xmlns=\"http://www.w3.org/1999/xhtml\"><p>This result has been reviewed and released by the laboratory. "
        + "Interpret it in the context of the clinical presentation.</p></div>";

    private static readonly Lazy<FaultRun> Clean = new(() => FaultRun.Generate(EngineRuns.GoldenModel, Seed, Patients, references: true));

    // The default model at reduced chart and lab density (rates are per resource, so density only sets the sample size).
    private static readonly Lazy<(EffectiveModel Model, FaultRun Run)> Default = new(() =>
    {
        JsonObject patch = JsonNode.Parse("""{"volumes":{"chart":{"density":0.05},"lab":{"density":0.25}}}""")!.AsObject();
        EffectiveModel model = ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("density", patch)]);
        return (model, FaultRun.Generate(model, Seed, 300));
    });

    [Fact]
    public void GivenDuplicateFaults_WhenRunGenerated_ThenEveryReferenceResolvesAndEveryDuplicateIsCounted()
    {
        // Arrange
        EffectiveModel model = FaultModels.WithFaults(scale: 1, rate: 0.3, FaultKind.ExactDuplicate, FaultKind.DuplicateIdentifier);

        // Act
        FaultRun run = FaultRun.Generate(model, Seed, Patients, references: true);

        // Assert
        ReferenceCensus.Dangling(run.Writer).ShouldBeEmpty();
        run.Records.Count.ShouldBeGreaterThan(100);
        run.Records.Select(record => (record.Kind, record.ResourceId)).ShouldBeUnique();
        foreach (ResourceKindInfo kind in ResourceKinds.All)
        {
            int added = run.Records.Count(record => record.Kind == kind.Kind);
            run.Writer.Get(kind.Kind).Count.ShouldBe(Clean.Value.Writer.Get(kind.Kind).Count + added, kind.Name);
        }

        Dictionary<(ResourceKind, string), byte[]> byId = run.ById();
        run.Records.Where(record => !byId.ContainsKey((record.Kind, record.ResourceId))).ShouldBeEmpty();
    }

    [Fact]
    public void GivenExactDuplicateWithOtherFaults_WhenGenerated_ThenEachCopyFollowsItsOriginalAndDiffersOnlyInId()
    {
        // Arrange: every other fault at 0.3, so the copy must repeat its original's decisions to match it.
        EffectiveModel model = FaultModels.WithFaults(
            scale: 1,
            [
                .. FaultModels.AllFaults
                    .Where(fault => fault is not FaultKind.ExactDuplicate and not FaultKind.DuplicateIdentifier)
                    .SelectMany(fault => FaultCatalogue.Get(fault).AppliesTo.Select(kind => (fault, kind, 0.3))),
                .. FaultCatalogue.Get(FaultKind.ExactDuplicate).AppliesTo.Select(kind => (FaultKind.ExactDuplicate, kind, 1.0)),
            ]);

        // Act
        FaultRun run = FaultRun.Generate(model, Seed, Patients);

        // Assert
        ILookup<string, FaultKind> faultsById = run.Records.ToLookup(record => record.ResourceId, record => record.Fault);
        int pairs = 0;
        foreach (ResourceKind kind in FaultCatalogue.Get(FaultKind.ExactDuplicate).AppliesTo)
        {
            IReadOnlyList<byte[]> clean = Clean.Value.Writer.Get(kind);
            IReadOnlyList<byte[]> faulted = run.Writer.Get(kind);
            faulted.Count.ShouldBe(2 * clean.Count, kind.ToString());
            for (int i = 0; i < clean.Count; i++)
            {
                byte[] original = faulted[2 * i];
                byte[] copy = faulted[2 * i + 1];
                string originalId = FaultRun.Id(original);
                string copyId = FaultRun.Id(copy);

                originalId.ShouldBe(FaultRun.Id(clean[i]));
                copyId.ShouldNotBe(originalId);
                Encoding.UTF8.GetString(copy).ShouldBe(Encoding.UTF8.GetString(original).Replace(originalId, copyId, StringComparison.Ordinal));
                faultsById[copyId].ShouldBe([.. faultsById[originalId], FaultKind.ExactDuplicate], ignoreOrder: true);
                pairs++;
            }
        }

        pairs.ShouldBeGreaterThan(500);
        run.Records.Count(record => record.Fault == FaultKind.ExactDuplicate).ShouldBe(pairs);
    }

    [Fact]
    public void GivenDuplicateIdentifierAtRateOne_WhenGenerated_ThenEachCopyKeepsTheIdentifierWithADifferentValue()
    {
        // Arrange
        EffectiveModel model = FaultModels.WithFaults(scale: 1, rate: 1, FaultKind.DuplicateIdentifier);

        // Act
        FaultRun run = FaultRun.Generate(model, Seed, Patients);

        // Assert
        int copies = 0;
        foreach (ResourceKind kind in FaultCatalogue.Get(FaultKind.DuplicateIdentifier).AppliesTo)
        {
            IReadOnlyList<byte[]> clean = Clean.Value.Writer.Get(kind);
            IReadOnlyList<byte[]> faulted = run.Writer.Get(kind);
            clean.Count.ShouldBeGreaterThan(0, kind.ToString());
            faulted.Count.ShouldBe(2 * clean.Count, kind.ToString());
            for (int i = 0; i < clean.Count; i++)
            {
                faulted[2 * i].ShouldBe(clean[i]);
                LeafDiff diff = LeafDiff.Of(clean[i], faulted[2 * i + 1]);
                diff.Changed.ShouldContain("id");
                if (diff.Before.ContainsKey("dataAbsentReason.coding[0].code"))
                {
                    // A result not performed is repeated as a performed measurement under its identifier.
                    diff.Added.ShouldContain("valueQuantity.value", diff.ToString());
                    diff.Added.ShouldAllBe(path => path.StartsWith("valueQuantity.", StringComparison.Ordinal) || path.StartsWith("interpretation[", StringComparison.Ordinal), diff.ToString());
                    diff.Removed.ShouldAllBe(path => path.StartsWith("dataAbsentReason.", StringComparison.Ordinal) || path.StartsWith("note[", StringComparison.Ordinal), diff.ToString());
                }
                else
                {
                    diff.Added.ShouldBeEmpty(diff.ToString());
                    diff.Removed.ShouldBeEmpty(diff.ToString());
                    string value = diff.Before.ContainsKey("valueString") ? "valueString" : "valueQuantity.value";
                    diff.Changed.ShouldContain(value, diff.ToString());
                    diff.Changed.ShouldAllBe(path => path == "id" || path == value || path == "interpretation[0].coding[0].code", diff.ToString());
                }

                copies++;
            }
        }

        run.Records.ShouldAllBe(record => record.Fault == FaultKind.DuplicateIdentifier);
        run.Records.Count.ShouldBe(copies);
    }

    [Fact]
    public void GivenConstantItemAtDuplicateIdentifierRateOne_WhenGenerated_ThenEachCopyMovesOneUnitInTheLastPlace()
    {
        // Arrange: a constant item re-draws its original value, so the copy must move to stay different.
        EffectiveModel constant = FaultModels.WithFaults(
            EngineRuns.Patched("""{"items":{"lab":{"2951-2":{"values":{"family":"const","value":140,"knots":null}}}}}"""),
            scale: 1,
            (FaultKind.DuplicateIdentifier, ResourceKind.LabObservation, 1.0));

        // Act
        FaultRun run = FaultRun.Generate(constant, Seed, 10);

        // Assert
        List<JsonNode> sodium = [.. EngineRuns.Parse(run.Writer, ResourceKind.LabObservation).Where(resource => (string)resource["code"]!["coding"]![0]!["code"]! == "2951-2")];
        sodium.Count.ShouldBeGreaterThan(10);
        for (int i = 0; i < sodium.Count; i += 2)
        {
            ((decimal)sodium[i]["valueQuantity"]!["value"]!).ShouldBe(140m);
            ((decimal)sodium[i + 1]["valueQuantity"]!["value"]!).ShouldBe(141m);
            ((string)sodium[i + 1]["identifier"]![0]!["value"]!).ShouldBe((string)sodium[i]["identifier"]![0]!["value"]!);
        }
    }

    [Fact]
    public void GivenDroppedOptionalLinkAtRateOne_WhenGenerated_ThenOnlyTheDischargeDispositionIsDroppedAndR4Valid()
    {
        // Arrange
        EffectiveModel model = FaultModels.WithFaults(scale: 1, rate: 1, FaultKind.DroppedOptionalLink);

        // Act
        FaultRun run = FaultRun.Generate(model, Seed, Patients);

        // Assert
        IReadOnlyList<byte[]> clean = Clean.Value.Writer.Get(ResourceKind.HospitalEncounter);
        IReadOnlyList<byte[]> faulted = run.Writer.Get(ResourceKind.HospitalEncounter);
        faulted.Count.ShouldBe(clean.Count);
        int dropped = 0;
        for (int i = 0; i < clean.Count; i++)
        {
            LeafDiff diff = LeafDiff.Of(clean[i], faulted[i]);
            diff.Added.ShouldBeEmpty();
            diff.Changed.ShouldBeEmpty();
            diff.Removed.ShouldAllBe(path => path.StartsWith("hospitalization.dischargeDisposition.", StringComparison.Ordinal), diff.ToString());
            if (diff.Removed.Count > 0)
            {
                dropped++;
                run.Records.ShouldContain(new FaultRecord(ResourceKind.HospitalEncounter, FaultRun.Id(faulted[i]), FaultKind.DroppedOptionalLink));
            }

            R4Validator.Errors(faulted[i]).ShouldBeEmpty();
        }

        dropped.ShouldBe(clean.Count(resource => resource.AsSpan().IndexOf("\"dischargeDisposition\""u8) >= 0));
        dropped.ShouldBeGreaterThan(0);
        run.Records.Count.ShouldBe(dropped);
    }

    [Fact]
    public void GivenCorrectedStatusAtRateOne_WhenGenerated_ThenOnlyTheStatusOfEveryPerformedResultChanges()
    {
        // Arrange
        EffectiveModel model = FaultModels.WithFaults(scale: 1, rate: 1, FaultKind.CorrectedStatus);

        // Act
        FaultRun run = FaultRun.Generate(model, Seed, Patients);

        // Assert
        int corrected = 0;
        foreach (ResourceKind kind in FaultCatalogue.Get(FaultKind.CorrectedStatus).AppliesTo)
        {
            IReadOnlyList<byte[]> clean = Clean.Value.Writer.Get(kind);
            IReadOnlyList<byte[]> faulted = run.Writer.Get(kind);
            clean.Count.ShouldBeGreaterThan(0, kind.ToString());
            faulted.Count.ShouldBe(clean.Count);
            for (int i = 0; i < clean.Count; i++)
            {
                LeafDiff diff = LeafDiff.Of(clean[i], faulted[i]);
                if (clean[i].AsSpan().IndexOf("\"status\":\"cancelled\""u8) >= 0)
                {
                    faulted[i].ShouldBe(clean[i]);
                    continue;
                }

                diff.Changed.ShouldBe(["status"], diff.ToString());
                (diff.Before["status"], diff.After["status"]).ShouldBe(("\"final\"", "\"corrected\""));
                diff.Added.ShouldBeEmpty();
                diff.Removed.ShouldBeEmpty();
                corrected++;
            }
        }

        run.Records.Count.ShouldBe(corrected);
    }

    [Fact]
    public void GivenBoilerplateNarrativeAtRateOne_WhenGenerated_ThenTheSameGeneratedNarrativeFollowsMeta()
    {
        // Arrange
        EffectiveModel model = FaultModels.WithFaults(scale: 1, rate: 1, FaultKind.BoilerplateNarrative);

        // Act
        FaultRun run = FaultRun.Generate(model, Seed, Patients);

        // Assert
        int narrated = 0;
        foreach (ResourceKind kind in FaultCatalogue.Get(FaultKind.BoilerplateNarrative).AppliesTo)
        {
            IReadOnlyList<byte[]> clean = Clean.Value.Writer.Get(kind);
            IReadOnlyList<byte[]> faulted = run.Writer.Get(kind);
            clean.Count.ShouldBeGreaterThan(0, kind.ToString());
            faulted.Count.ShouldBe(clean.Count);
            for (int i = 0; i < clean.Count; i++)
            {
                LeafDiff diff = LeafDiff.Of(clean[i], faulted[i]);
                diff.Added.ShouldBe(["text.status", "text.div"], diff.ToString());
                diff.After["text.status"].ShouldBe("\"generated\"");
                ((string)JsonNode.Parse(diff.After["text.div"])!).ShouldBe(Narrative);
                diff.Changed.ShouldBeEmpty();
                diff.Removed.ShouldBeEmpty();
                JsonNode.Parse(faulted[i])!.AsObject().Select(property => property.Key).Take(5).ShouldBe(["resourceType", "id", "meta", "text", "identifier"]);
                narrated++;
            }
        }

        run.Records.Count.ShouldBe(narrated);
    }

    [Fact]
    public void GivenEveryFault_WhenAtLeast500FaultedResourcesValidated_ThenR4Valid()
    {
        // Arrange
        EffectiveModel model = FaultModels.WithFaults(scale: 1, rate: 0.5, FaultModels.AllFaults);
        FaultRun run = FaultRun.Generate(model, Seed, Patients);
        Dictionary<(ResourceKind Kind, string Id), byte[]> faulted = run.ById();

        // Up to 80 resources per fault, in record order, so every fault (duplicates and narratives included) is represented.
        HashSet<(ResourceKind Kind, string Id)> sample = [];
        foreach (IGrouping<FaultKind, FaultRecord> group in run.Records.GroupBy(record => record.Fault))
        {
            sample.UnionWith(group.Select(record => (record.Kind, record.ResourceId)).Distinct().Take(80));
        }

        // Act
        List<string> errors = [.. sample.SelectMany(key => R4Validator.Errors(faulted[key]))];

        // Assert
        run.Records.Select(record => record.Fault).Distinct().ShouldBe(FaultModels.AllFaults, ignoreOrder: true);
        sample.Count.ShouldBeGreaterThanOrEqualTo(500);
        errors.ShouldBeEmpty();
    }

    [Fact]
    public void GivenCapAndFaults_WhenGenerated_ThenLedgerNamesExactlyTheWrittenResourcesFaults()
    {
        // Arrange: the uncapped run's records restricted to what the capped run wrote are the capped run's records.
        EffectiveModel uncapped = FaultModels.WithFaults(scale: 1, rate: 0.3, FaultModels.AllFaults);
        JsonObject capped = uncapped.Merged;
        ((JsonObject)capped["volumes"]!)["maxResourcesPerPatient"] = 60;
        EffectiveModel cappedModel = ModelLoader.Load([new ModelLayer("capped", capped)]);
        FaultRun full = FaultRun.Generate(uncapped, Seed, Patients);

        // Act
        FaultRun run = FaultRun.Generate(cappedModel, Seed, Patients);

        // Assert
        Dictionary<(ResourceKind Kind, string Id), byte[]> written = run.ById();
        written.Count.ShouldBeLessThan(full.ById().Count, "the cap must drop resources");
        run.Records.ShouldNotBeEmpty();
        run.Records.Where(record => !written.ContainsKey((record.Kind, record.ResourceId))).ShouldBeEmpty();
        run.Records.ShouldBe([.. full.Records.Where(record => written.ContainsKey((record.Kind, record.ResourceId)))]);
    }

    [Fact]
    public void GivenDefaultModelAtScaleZero_WhenGenerated_ThenBytesEqualTheCleanBase()
    {
        // Arrange: --messiness 0 sets messiness.scale to 0; the clean base rates no fault at all.
        JsonObject scaleZero = JsonNode.Parse("""{"messiness":{"scale":0}}""")!.AsObject();
        JsonObject noFaults = JsonNode.Parse("""{"messiness":{"faults":null}}""")!.AsObject();
        EffectiveModel messy = ModelLoader.LoadDefault();
        EffectiveModel quiet = ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("cli", scaleZero)]);
        EffectiveModel clean = ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("clean", noFaults)]);

        // Act
        FaultRun quietRun = FaultRun.Generate(quiet, Seed, 3, references: true);
        FaultRun cleanRun = FaultRun.Generate(clean, Seed, 3, references: true);

        // Assert
        messy.Model.Messiness.Faults.ShouldNotBeEmpty();
        clean.Model.Messiness.Faults.ShouldBeEmpty();
        quietRun.Records.ShouldBeEmpty();
        EngineRuns.Render(quietRun.Writer).ShouldBe(EngineRuns.Render(cleanRun.Writer));
    }

    [Fact]
    public void GivenDefaultModel_WhenGenerated_ThenEveryRatedFaultIsObservedWithinBinomialBounds()
    {
        // Arrange
        (EffectiveModel model, FaultRun run) = Default.Value;
        HashSet<(ResourceKind Kind, string Id)> duplicates = run.Duplicates();
        Dictionary<(FaultKind, ResourceKind), int> counts = run.Records
            .Where(record => record.Fault is FaultKind.ExactDuplicate or FaultKind.DuplicateIdentifier || !duplicates.Contains((record.Kind, record.ResourceId)))
            .GroupBy(record => (record.Fault, record.Kind))
            .ToDictionary(group => group.Key, group => group.Count());

        // Act / Assert: every rated fault on every kind, observed over the kind's original resources.
        List<string> misses = [];
        foreach ((string faultName, IReadOnlyDictionary<string, double> rates) in model.Model.Messiness.Faults)
        {
            FaultKind fault = Enum.Parse<FaultKind>(faultName);
            foreach ((string kindName, double _) in rates)
            {
                ResourceKind kind = ResourceKinds.All.Single(info => info.Name == kindName).Kind;
                long originals = run.Writer.Get(kind).Count - duplicates.Count(duplicate => duplicate.Kind == kind);
                double target = DefaultModelTargets.Observed[(fault, kind)];
                double observed = (double)counts.GetValueOrDefault((fault, kind)) / originals;
                double bound = Z999 * Math.Sqrt(target * (1 - target) / originals);
                if (originals == 0 || Math.Abs(observed - target) > bound)
                {
                    misses.Add(string.Create(CultureInfo.InvariantCulture, $"{fault} on {kind}: observed {observed:G4} of {originals}, target {target} ± {bound:G3}"));
                }
            }
        }

        misses.ShouldBeEmpty();
        DefaultModelTargets.Observed.Keys.ShouldBe(
            [.. model.Model.Messiness.Faults.SelectMany(fault => fault.Value.Keys.Select(kind => (Enum.Parse<FaultKind>(fault.Key), ResourceKinds.All.Single(info => info.Name == kind).Kind)))],
            ignoreOrder: true);
    }

    [Fact]
    public void GivenDefaultModel_WhenOutputRead_ThenHeadlineMessIsVisibleInTheBytes()
    {
        // Arrange
        (_, FaultRun run) = Default.Value;
        HashSet<(ResourceKind Kind, string Id)> duplicates = run.Duplicates();

        // Act
        (double lab, int labCount) = UnitlessShare(run, ResourceKind.LabObservation, duplicates);
        (double chart, int chartCount) = UnitlessShare(run, ResourceKind.IcuChartObservation, duplicates);
        IReadOnlyList<byte[]> encounters = run.Writer.Get(ResourceKind.HospitalEncounter);
        double undisposed = (double)encounters.Count(resource => resource.AsSpan().IndexOf("\"dischargeDisposition\""u8) < 0) / encounters.Count;

        // Assert: results without a unit (lab 5.8%, chart 14%, with the 0.1% authored variants elsewhere) and 15% of
        // hospital encounters without a discharge disposition.
        Math.Abs(lab - 0.058).ShouldBeLessThan(Z999 * Math.Sqrt(0.058 * 0.942 / labCount));
        Math.Abs(chart - 0.14).ShouldBeLessThan(Z999 * Math.Sqrt(0.14 * 0.86 / chartCount));
        Math.Abs(undisposed - 0.15).ShouldBeLessThan(Z999 * Math.Sqrt(0.15 * 0.85 / encounters.Count));
    }

    // The share of a kind's original results with a value quantity that has no unit.
    private static (double Share, int Count) UnitlessShare(FaultRun run, ResourceKind kind, HashSet<(ResourceKind Kind, string Id)> duplicates)
    {
        List<byte[]> quantities =
        [
            .. run.Writer.Get(kind).Where(resource => !duplicates.Contains((kind, FaultRun.Id(resource))) && resource.AsSpan().IndexOf("\"valueQuantity\""u8) >= 0),
        ];
        int unitless = quantities.Count(resource =>
        {
            JsonNode quantity = JsonNode.Parse(resource)!["valueQuantity"]!;
            return quantity["unit"] is null;
        });
        return ((double)unitless / quantities.Count, quantities.Count);
    }
}
