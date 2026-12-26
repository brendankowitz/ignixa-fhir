// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// The exact counts the learner records under <c>support.&lt;section&gt;.cells</c> for every written cell, checked against
/// the engine's own output, and their absence for suppressed cells.
/// </summary>
public class CellSupportTests
{
    private const int Patients = 120;
    private const ulong Seed = 42;

    private static readonly Lazy<(InMemoryResourceWriter Writer, JsonObject Learned)> Golden = new(() => Learn(new LearnOptions()));

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenEveryWrittenSectionRecordsItsCells()
    {
        // Act
        JsonObject learned = Golden.Value.Learned;

        // Assert
        foreach (string section in new[] { "population", "timeline", "topology", "volumes", "chains", "items", "panels", "baselines" })
        {
            learned["support"]![section]!["cells"]!.AsObject().Count.ShouldBeGreaterThan(0, section);
        }
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenPopulationCellsCountEveryPatient()
    {
        // Act
        JsonNode cells = Cells("population");

        // Assert
        Records(cells, "$.population.birthYear").ShouldBe(Patients);
        PatientsOf(cells, "$.population.birthYear").ShouldBe(Patients);
        Records(cells, "$.population.gender").ShouldBe(Patients);
        Records(cells, "$.population.deceasedShare").ShouldBe(Patients);
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenAChainShareRecordsItsParentsAsTrials()
    {
        // Act
        JsonNode cells = Cells("chains");

        // Assert
        Records(cells, "$.chains.requestToDispense.share").ShouldBe(Golden.Value.Writer.Get(ResourceKind.MedicationRequest).Count);
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenAMeasuredItemRecordsItsValuesAndDistinctPatients()
    {
        // Arrange: the first lab item learned, from its results with a value.
        string code = Golden.Value.Learned["items"]!["lab"]!.AsObject().First().Key;
        JsonObject[] results =
        [
            .. EngineRuns.Parse(Golden.Value.Writer, ResourceKind.LabObservation)
                .Where(lab => (string)lab["code"]!["coding"]![0]!["code"]! == code && lab.ContainsKey("valueQuantity")),
        ];

        // Act
        JsonNode cells = Cells("items");

        // Assert
        Records(cells, $"$.items.lab.{code}.values").ShouldBe(results.Length);
        PatientsOf(cells, $"$.items.lab.{code}.values").ShouldBe(results.Select(lab => (string)lab["subject"]!["reference"]!).Distinct().Count());
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenAVolumeGroupsBinsCountEveryHospitalStay()
    {
        // Act: a group enough patients have events of in every bin, so it is learned.
        JsonNode cells = Cells("volumes");
        long stays = StayCensus.LosBins.Keys.Sum(bin => Records(cells, $"$.volumes.diagnosis.counts.{bin}"));

        // Assert
        stays.ShouldBe(Golden.Value.Writer.Get(ResourceKind.HospitalEncounter).Count);
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenACodedCatalogRecordsItsPicks()
    {
        // Arrange: the conditions whose code the catalog wrote (a suppressed code's picks are not its records).
        HashSet<string> written = [.. Golden.Value.Learned["items"]!["diagnosis"]!.AsObject().Select(entry => entry.Key)];
        int conditions = new[] { ResourceKind.HospitalCondition, ResourceKind.EdCondition }
            .Sum(kind => EngineRuns.Parse(Golden.Value.Writer, kind).Count(condition => written.Contains((string)condition["code"]!["coding"]![0]!["code"]!)));

        // Act
        JsonNode cells = Cells("items");

        // Assert
        Records(cells, "$.items.diagnosis").ShouldBe(conditions);
    }

    [Fact]
    public void GivenEveryCellSuppressed_WhenLearned_ThenNoCellIsRecorded()
    {
        // Act
        JsonObject learned = Learn(new LearnOptions(MinPatientsPerCell: 1000)).Learned;

        // Assert
        foreach ((string section, JsonNode? support) in learned["support"]!.AsObject())
        {
            if (support is JsonObject sectionSupport && sectionSupport["cells"] is JsonObject cells)
            {
                cells.Count.ShouldBe(0, section);
            }
        }
    }

    private static JsonNode Cells(string section) => Golden.Value.Learned["support"]![section]!["cells"]!;

    private static long Records(JsonNode cells, string path) => (long)cells[path]!["records"]!;

    private static long PatientsOf(JsonNode cells, string path) => (long)cells[path]!["patients"]!;

    private static (InMemoryResourceWriter Writer, JsonObject Learned) Learn(LearnOptions options)
    {
        EffectiveModel model = EngineRuns.GoldenModel;
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, Patients);
        var learner = new ModelLearner(KindMap.ForEngine(model), options, model.Model);
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            long line = 0;
            foreach (byte[] json in writer.Get(info.Kind))
            {
                learner.Observe(new CorpusRecord($"{info.PathSegment}.ndjson", ++line, json));
            }
        }

        return (writer, learner.CompleteExact());
    }
}
