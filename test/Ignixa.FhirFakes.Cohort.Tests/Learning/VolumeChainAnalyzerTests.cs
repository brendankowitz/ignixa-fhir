// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// Round-trips the volumes and chains sections and checks the reference-path census: generate a corpus from a known
/// model, learn it back and compare with the generating model.
/// </summary>
public class VolumeChainAnalyzerTests
{
    private const ulong Seed = 42;
    private const int Patients = 2000;

    // Two-sided 99% normal quantile.
    private const double Z99 = 2.5758;

    private static readonly string[] Bins = ["long", "medium", "short"];

    private static readonly Lazy<Corpus> Golden = new(() => Corpus.Of(EngineRuns.GoldenModel, Patients));

    private static readonly Lazy<Corpus> Plateaus = new(() => Corpus.Of(EngineRuns.Patched(PlateauPatch()), Patients));

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenEveryChainShareIsWithinTheBinomialNinetyNinePercentIntervalOfTheModel()
    {
        // Arrange
        Corpus corpus = Golden.Value;
        (string Name, ResourceKind Parent)[] chains =
        [
            (ChainNames.OrganismToSusceptibility, ResourceKind.MicrobiologyOrganismObservation),
            (ChainNames.RequestToAdministration, ResourceKind.MedicationRequest),
            (ChainNames.RequestToDispense, ResourceKind.MedicationRequest),
            (ChainNames.TestToOrganism, ResourceKind.MicrobiologyTestObservation),
        ];

        // Act
        IReadOnlyDictionary<string, ChainSpec> learned = corpus.Merged.Chains;

        // Assert
        corpus.Learned["chains"]!.AsObject().Select(chain => chain.Key).ShouldBe(ChainNames.All);
        foreach ((string name, ResourceKind parent) in chains)
        {
            double share = corpus.Model.Model.Chains[name].Share;
            int parents = corpus.Writer.Get(parent).Count;
            parents.ShouldBeGreaterThan(1000, name);
            double halfWidth = Z99 * Math.Sqrt(share * (1 - share) / parents);
            learned[name].Share.ShouldBe(share, halfWidth + 0.00005, name);
        }
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenEveryChainsChildrenMedianMatchesTheModelAndIsAtLeastOne()
    {
        // Arrange
        Corpus corpus = Golden.Value;

        // Act / Assert
        foreach (string name in ChainNames.All)
        {
            DistributionSpec learned = corpus.Merged.Chains[name].Children;
            learned.Family.ShouldBe("quantiles", name);
            learned.Knots!.Min().ShouldBeGreaterThanOrEqualTo(1, name);
            Median(learned).ShouldBe(Math.Round(Median(corpus.Model.Model.Chains[name].Children), MidpointRounding.AwayFromZero), 0.1, name);
        }
    }

    [Fact]
    public void GivenPlateauCorpus_WhenLearned_ThenEveryGroupsPerBinCountMedianIsWithinTenPercentOfTheModel()
    {
        // Arrange
        Corpus corpus = Plateaus.Value;

        // Act
        JsonObject volumes = corpus.Learned["volumes"]!.AsObject();

        // Assert
        corpus.Model.Model.Volumes.Lab!.Density.ShouldBe(0.5);
        Median(corpus.Merged.Volumes.Lab!.Counts["long"]).ShouldBe(12, 1.2);
        volumes.Select(group => group.Key).ShouldBe(VolumeGroupDefinition.All.Select(group => group.Name).Order(StringComparer.Ordinal));
        foreach (VolumeGroupDefinition definition in VolumeGroupDefinition.All)
        {
            VolumeGroup generating = definition.Select(corpus.Model.Model.Volumes)!;
            VolumeGroup learned = definition.Select(corpus.Merged.Volumes)!;
            learned.Density.ShouldBe(1, definition.Name);
            ((double)volumes[definition.Name]!["density"]!).ShouldBe(1, definition.Name);
            foreach (string bin in Bins)
            {
                volumes[definition.Name]!["counts"]![bin].ShouldNotBeNull($"{definition.Name}.{bin}");
                double expected = Math.Round(Median(generating.Counts[bin]) * generating.Density, MidpointRounding.AwayFromZero);
                Median(learned.Counts[bin]).ShouldBe(expected, expected * 0.1, $"{definition.Name}.{bin}");
            }
        }
    }

    [Fact]
    public void GivenStaysWithoutCultures_WhenLearned_ThenTheyCountAsZeroSoTheShortBinMedianIsZero()
    {
        // Arrange: 62.5% of short stays have no specimen sent, so the median is 0 only if they are counted.
        Corpus corpus = Plateaus.Value;

        // Act
        DistributionSpec shortStays = corpus.Merged.Volumes.Microbiology!.Counts["short"];

        // Assert
        Median(shortStays).ShouldBe(0);
        shortStays.Knots![^1].ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenLongIcuBinThinnerThanTheCellThreshold_WhenLearned_ThenChartIsOmittedAndKeepsTheBaseCountsAndDensity()
    {
        // Arrange: a threshold just above the long ICU bin's patients, which the short and medium bins still pass.
        Corpus corpus = Golden.Value;
        Dictionary<string, int> icuPatients = IcuPatientsByBin(corpus.Writer);
        int threshold = icuPatients["long"] + 1;
        icuPatients["long"].ShouldBeGreaterThan(0);
        icuPatients["short"].ShouldBeGreaterThanOrEqualTo(threshold);
        icuPatients["medium"].ShouldBeGreaterThanOrEqualTo(threshold);
        VolumeGroup generating = corpus.Model.Model.Volumes.Chart!;
        generating.Density.ShouldBe(0.1);

        // Act
        JsonObject learned = Learn(corpus.Model, Records(corpus.Writer), new LearnOptions(MinPatientsPerCell: threshold));
        VolumeGroup merged = ModelLoader.Load([new ModelLayer("generating", corpus.Model.Merged), new ModelLayer("learned", learned)]).Model.Volumes.Chart!;

        // Assert
        learned["volumes"]?["chart"].ShouldBeNull();
        learned["support"]!["volumes"]!["suppressedGroups"]!.AsArray().Select(name => (string)name!).ShouldContain("chart");
        merged.Density.ShouldBe(0.1);
        foreach (string bin in Bins)
        {
            merged.Counts[bin].Knots.ShouldBe(generating.Counts[bin].Knots, bin);
        }

        // Every group the layer does learn is whole: all bins and density 1.
        JsonObject volumes = learned["volumes"]!.AsObject();
        volumes.Count.ShouldBeGreaterThan(0);
        foreach ((string name, JsonNode? group) in volumes)
        {
            ((double)group!["density"]!).ShouldBe(1, name);
            group["counts"]!.AsObject().Select(entry => entry.Key).ShouldBe(Bins, name);
        }
    }

    [Fact]
    public void GivenPlateauCorpus_WhenLearned_ThenKnotCountFollowsTheDistinctPatientsOfEachCell()
    {
        // Arrange
        Corpus corpus = Plateaus.Value;

        // Act
        JsonNode labShort = corpus.Learned["volumes"]!["lab"]!["counts"]!["short"]!;

        // Assert: well over 330 patients have a short stay, so the table has the most knots.
        labShort["family"]!.GetValue<string>().ShouldBe("quantiles");
        labShort["knots"]!.AsArray().Count.ShouldBe(SectionCells.KnotCount);
        ((long)corpus.Learned["support"]!["volumes"]!["suppressedCells"]!).ShouldBe(0);
        ((long)corpus.Learned["support"]!["volumes"]!["unattributedRecords"]!).ShouldBe(0);
    }

    [Fact]
    public void GivenCorpusThinnerThanTheCellThreshold_WhenLearned_ThenNoVolumeOrChainIsWrittenAndCellsAreCounted()
    {
        // Arrange / Act
        Corpus corpus = Corpus.Of(EngineRuns.GoldenModel, 5, new LearnOptions(MinPatientsPerCell: 10));

        // Assert
        corpus.Learned["volumes"].ShouldBeNull();
        corpus.Learned["chains"].ShouldBeNull();
        ((long)corpus.Learned["support"]!["volumes"]!["suppressedCells"]!).ShouldBeGreaterThan(0);
        ((long)corpus.Learned["support"]!["chains"]!["suppressedCells"]!).ShouldBeGreaterThan(0);
        ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("learned", corpus.Learned)]).Model.Chains.Count.ShouldBe(4);
    }

    [Fact]
    public void GivenIcuRecordsWithoutTheirIcuEncounters_WhenLearned_ThenTheirGroupsAreListedAsSuppressed()
    {
        // Arrange: every ICU-scoped group keeps its records but has no ICU stay to count them against.
        Corpus corpus = Golden.Value;
        CorpusRecord[] records = [.. Records(corpus.Writer).Where(record => record.SourceName != $"{ResourceKinds.Get(ResourceKind.IcuEncounter).PathSegment}.ndjson")];

        // Act
        JsonObject learned = Learn(corpus.Model, records, new LearnOptions());

        // Assert
        learned["volumes"]!["chart"].ShouldBeNull();
        learned["volumes"]!["lab"].ShouldNotBeNull();
        JsonNode support = learned["support"]!["volumes"]!;
        support["suppressedGroups"]!.AsArray().Select(name => (string)name!).ShouldContain("chart");
        ((long)support["unmatchedEvents"]!).ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenModelWithoutMicrobiology_WhenLearned_ThenItsGroupAndChainsAreNotLearnedAsZero()
    {
        // Arrange / Act
        Corpus corpus = Corpus.Of(EngineRuns.Patched("""{"volumes":{"microbiology":null}}"""), 400);

        // Assert
        corpus.Learned["volumes"]!["microbiology"].ShouldBeNull();
        corpus.Learned["volumes"]!["lab"].ShouldNotBeNull();
        corpus.Learned["support"]!["volumes"]!["groupsWithoutRecords"]!.AsArray().Select(name => (string)name!).ShouldBe(["microbiology"]);
        corpus.Learned["chains"]!.AsObject().Select(chain => chain.Key).ShouldBe([ChainNames.RequestToAdministration, ChainNames.RequestToDispense]);
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenLayerMergesOverTheDefaultModel()
    {
        // Arrange
        Corpus corpus = Golden.Value;

        // Act
        // Panels are learned for the generating (golden) model's panel definitions, which differ from the default's.
        JsonObject layer = corpus.Learned.DeepClone().AsObject();
        layer.Remove("panels");
        EffectiveModel loaded = ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("learned", layer)]);

        // Assert
        loaded.Model.Volumes.Lab!.Density.ShouldBe(1);
        loaded.Model.Volumes.Lab.Counts["medium"].Knots.ShouldBe(corpus.Merged.Volumes.Lab!.Counts["medium"].Knots);
        loaded.Model.Chains[ChainNames.RequestToDispense].Share.ShouldBe(corpus.Merged.Chains[ChainNames.RequestToDispense].Share);
        JsonNode volumes = corpus.Learned["support"]!["volumes"]!;
        JsonNode chains = corpus.Learned["support"]!["chains"]!;
        ((long)volumes["unattributedRecords"]!).ShouldBe(0);
        ((long)volumes["unmatchedEvents"]!).ShouldBe(0);
        ((long)volumes["unbinnedEncounters"]!).ShouldBe(0);
        volumes["suppressedGroups"]!.AsArray().ShouldBeEmpty();
        volumes["groupsWithoutRecords"]!.AsArray().ShouldBeEmpty();
        ((long)chains["orphanChildren"]!).ShouldBe(0);
        ((long)chains["unlinkedChildren"]!).ShouldBe(0);
        string json = corpus.Learned.ToJsonString();
        json.ShouldNotContain("Specimen/");
        json.ShouldNotContain("MedicationRequest/");
        json.ShouldNotContain("Observation/");
    }

    [Fact]
    public void GivenSameRecordsShuffledAcrossFiles_WhenLearned_ThenIdenticalModel()
    {
        // Arrange: every fault, duplicate groups included.
        EffectiveModel model = EngineRuns.FaultGoldenModel;
        List<CorpusRecord> records = [.. Records(EngineRuns.GenerateRun(model, Seed, 0, 300))];
        CorpusRecord[] shuffled =
        [
            .. records.Select((record, index) => (Record: record, Order: StableHash.Mix((ulong)index + 11)))
                .OrderBy(pair => pair.Order)
                .Select((pair, line) => new CorpusRecord($"part-{line % 3}.ndjson", line + 1, pair.Record.Json)),
        ];

        // Act
        string inOrder = Learn(model, records, new LearnOptions()).ToJsonString();
        string outOfOrder = Learn(model, shuffled, new LearnOptions()).ToJsonString();

        // Assert
        outOfOrder.ShouldBe(inOrder);
        inOrder.ShouldContain("\"volumes\"");
        inOrder.ShouldContain("\"chains\"");
        inOrder.ShouldContain("\"references\"");
    }

    [Fact]
    public void GivenCleanEngineCorpus_WhenCensused_ThenEveryReferenceOnEveryPathResolves()
    {
        // Arrange
        Corpus corpus = Golden.Value;

        // Act
        IReadOnlyDictionary<string, (long Total, long Resolved)> paths = Census(Records(corpus.Writer));

        // Assert
        paths.Keys.ShouldBe(paths.Keys.Order(StringComparer.Ordinal));
        string[] expectedPaths =
        [
            "Encounter.location.location",
            "Encounter.partOf",
            "Encounter.serviceProvider",
            "Location.managingOrganization",
            "MedicationAdministration.request",
            "MedicationDispense.authorizingPrescription",
            "MedicationRequest.medicationReference",
            "Observation.derivedFrom",
            "Observation.encounter",
            "Observation.specimen",
            "Patient.managingOrganization",
            "Specimen.subject",
        ];
        expectedPaths.Except(paths.Keys).ShouldBeEmpty();
        foreach ((string path, (long total, long resolved)) in paths)
        {
            total.ShouldBeGreaterThan(0, path);
            resolved.ShouldBe(total, path);
        }

        long expected = ReferenceCensus.Dangling(corpus.Writer).Count;
        expected.ShouldBe(0);
        paths.Values.Sum(counts => counts.Total).ShouldBe(AllReferences(corpus.Writer));
    }

    [Fact]
    public void GivenCorpusWithOneSpecimenRemoved_WhenCensused_ThenExactlyItsReferencesAreUnresolved()
    {
        // Arrange
        Corpus corpus = Golden.Value;
        JsonObject removed = EngineRuns.Parse(corpus.Writer, ResourceKind.LabSpecimen).First();
        string reference = $"Specimen/{(string)removed["id"]!}";
        int injected = EngineRuns.Parse(corpus.Writer, ResourceKind.LabObservation).Count(observation => (string?)observation["specimen"]?["reference"] == reference);
        injected.ShouldBeGreaterThan(0);
        CorpusRecord[] records = [.. Records(corpus.Writer).Where(record => !IsResource(record, reference))];

        // Act
        IReadOnlyDictionary<string, (long Total, long Resolved)> paths = Census(records);
        JsonObject learned = Learn(corpus.Model, records, new LearnOptions());

        // Assert
        foreach ((string path, (long total, long resolved)) in paths)
        {
            (total - resolved).ShouldBe(path == "Observation.specimen" ? injected : 0, path);
        }

        JsonNode specimen = learned["support"]!["references"]!["Observation.specimen"]!;
        ((long)specimen["total"]! - (long)specimen["resolved"]!).ShouldBe(injected);
    }

    [Fact]
    public void GivenRecordsInReverseOrder_WhenCensused_ThenForwardReferencesResolveToTheSameCounts()
    {
        // Arrange
        CorpusRecord[] records = [.. Records(Golden.Value.Writer)];

        // Act
        IReadOnlyDictionary<string, (long Total, long Resolved)> forward = Census(records);
        IReadOnlyDictionary<string, (long Total, long Resolved)> backward = Census(Enumerable.Reverse(records));

        // Assert
        backward.ShouldBe(forward);
    }

    [Theory]
    [InlineData("""{"reference":"urn:uuid:7c0e9f2a-1111-4b7e-9a35-000000000001"}""", 0)]
    [InlineData("""{"reference":"#contained-1"}""", 0)]
    [InlineData("""{"reference":"Patient/p1"}""", 1)]
    [InlineData("""{"reference":"https://example.org/fhir/Patient/p1/_history/3"}""", 1)]
    [InlineData("""{"reference":"Patient/p2"}""", 0)]
    public void GivenReferenceForm_WhenCensused_ThenOnlyALiteralReferenceToAPresentResourceResolves(string subject, long resolved)
    {
        // Arrange
        var census = new ReferencePathCensus();

        // Act
        census.Observe(Element("""{"resourceType":"Patient","id":"p1"}"""));
        census.Observe(Element($$"""{"resourceType":"Observation","id":"o1","subject":{{subject}}}"""));

        // Assert
        census.Paths.ShouldBe(new Dictionary<string, (long, long)> { ["Observation.subject"] = (1, resolved) });
    }

    [Fact]
    public void GivenPropertyNameThatIsNotAFhirElementName_WhenCensused_ThenItsReferencesAreNotReported()
    {
        // Arrange
        var census = new ReferencePathCensus();

        // Act
        census.Observe(Element("""{"resourceType":"Observation","id":"o1","free text name":{"reference":"Patient/p1"},"focus":[{"reference":"Patient/p1"}]}"""));

        // Assert
        census.Paths.Keys.ShouldBe(["Observation.focus"]);
    }

    [Fact]
    public void GivenVolumesSection_WhenEveryGroupPropertyIsReflected_ThenEachHasExactlyOneDefinitionInDocumentOrder()
    {
        // Arrange
        PropertyInfo[] properties = [.. typeof(VolumesSection).GetProperties().Where(property => property.PropertyType == typeof(VolumeGroup))];
        var group = new VolumeGroup();

        // Act / Assert
        properties.Length.ShouldBe(16);
        foreach (PropertyInfo property in properties)
        {
            var volumes = new VolumesSection();
            property.SetValue(volumes, group);
            VolumeGroupDefinition.All.Count(definition => ReferenceEquals(definition.Select(volumes), group)).ShouldBe(1, property.Name);
        }

        VolumeGroupDefinition.All.Select(definition => definition.Name).ShouldBe(new VolumesSection().Groups().Select(entry => entry.Name));
        VolumeGroupDefinition.All.Select(definition => definition.Kind).Distinct().Count().ShouldBe(VolumeGroupDefinition.All.Count);
    }

    // Distinct patients with an ICU stay in each LOS bin of the default edges, from the ICU encounters' periods.
    private static Dictionary<string, int> IcuPatientsByBin(InMemoryResourceWriter writer)
    {
        Dictionary<string, HashSet<string>> patients = new() { ["short"] = [], ["medium"] = [], ["long"] = [] };
        foreach (JsonObject encounter in EngineRuns.Parse(writer, ResourceKind.IcuEncounter))
        {
            double days = (DateTimeOffset.Parse((string)encounter["period"]!["end"]!, CultureInfo.InvariantCulture)
                - DateTimeOffset.Parse((string)encounter["period"]!["start"]!, CultureInfo.InvariantCulture)).TotalDays;
            string bin = days < 2 ? "short" : days < 7 ? "medium" : "long";
            patients[bin].Add((string)encounter["subject"]!["reference"]!);
        }

        return patients.ToDictionary(bin => bin.Key, bin => bin.Value.Count);
    }

    private static double Median(DistributionSpec spec) => DistributionFactory.Create(spec, "$").Sample(0.5);

    // Every group's count per bin rests on a plateau holding half the mass at its median, with medians distinct per bin
    // so a group binned by the wrong encounter would not match; short-stay cultures are mostly zero. Most groups draw at
    // density 0.5, so the round trip is checked at the effective volume. The golden model's
    // const edTriage value is cleared.
    private static string PlateauPatch()
    {
        var volumes = new JsonObject();
        foreach (VolumeGroupDefinition definition in VolumeGroupDefinition.All)
        {
            // Conditions and statements never repeat a code, so their counts stay below the golden catalogs' sizes.
            (int Short, int Medium, int Long) medians = definition.Name switch
            {
                "diagnosis" or "edDiagnosis" => (2, 4, 6),
                "edMedicationStatement" => (1, 2, 3),
                "microbiology" => (0, 3, 6),
                _ => (6, 12, 24),
            };

            // The other groups draw at half density, so their effective medians are 3, 6 and 12.
            bool halved = definition.Name is not ("diagnosis" or "edDiagnosis" or "edMedicationStatement" or "microbiology");
            volumes[definition.Name] = new JsonObject
            {
                ["density"] = halved ? 0.5 : 1,
                ["counts"] = new JsonObject
                {
                    ["short"] = Plateau(medians.Short),
                    ["medium"] = Plateau(medians.Medium),
                    ["long"] = Plateau(medians.Long),
                },
            };
        }

        return new JsonObject { ["volumes"] = volumes }.ToJsonString();

        static JsonObject Plateau(int median) => new()
        {
            ["family"] = "quantiles",
            ["value"] = null,
            ["knots"] = median == 0 ? new JsonArray(0, 0, 0, 1, 3) : new JsonArray(Math.Max(0, median - 2), median, median, median, median + 3),
        };
    }

    private static IEnumerable<CorpusRecord> Records(InMemoryResourceWriter writer) =>
        ResourceKinds.All.SelectMany(info => writer.Get(info.Kind).Select((json, line) => new CorpusRecord($"{info.PathSegment}.ndjson", line + 1, json)));

    private static JsonObject Learn(EffectiveModel model, IEnumerable<CorpusRecord> records, LearnOptions options)
    {
        var learner = new ModelLearner(KindMap.ForEngine(model), options, model.Model);
        foreach (CorpusRecord record in records)
        {
            learner.Observe(record);
        }

        return learner.Complete();
    }

    private static IReadOnlyDictionary<string, (long Total, long Resolved)> Census(IEnumerable<CorpusRecord> records)
    {
        var census = new ReferencePathCensus();
        foreach (CorpusRecord record in records)
        {
            using var document = JsonDocument.Parse(record.Json);
            census.Observe(document.RootElement);
        }

        return census.Paths;
    }

    private static long AllReferences(InMemoryResourceWriter writer) =>
        ResourceKinds.All.Sum(info => EngineRuns.Parse(writer, info.Kind).Sum(resource => (long)ReferenceCensus.References(resource, "r").Count()));

    private static bool IsResource(CorpusRecord record, string reference)
    {
        JsonObject resource = JsonNode.Parse(record.Json.Span)!.AsObject();
        return $"{(string)resource["resourceType"]!}/{(string)resource["id"]!}" == reference;
    }

    private static JsonElement Element(string json)
    {
        using var document = JsonDocument.Parse(Encoding.UTF8.GetBytes(json));
        return document.RootElement.Clone();
    }

    private sealed record Corpus(EffectiveModel Model, InMemoryResourceWriter Writer, JsonObject Learned, CohortModel Merged)
    {
        public static Corpus Of(EffectiveModel model, int patients, LearnOptions? options = null)
        {
            InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, patients);
            JsonObject learned = Learn(model, Records(writer), options ?? new LearnOptions());

            // Merged over the generating model so every learned distribution is read exactly as the engine would read it.
            CohortModel merged = ModelLoader.Load([new ModelLayer("generating", model.Merged), new ModelLayer("learned", learned)]).Model;
            return new Corpus(model, writer, learned, merged);
        }
    }
}
