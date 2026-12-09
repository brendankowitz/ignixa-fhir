// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// Round-trips the population, timeline and topology sections: generate a corpus from a known model, learn it back with
/// the built-in analyzers and compare the learned sections with the generating ones.
/// </summary>
public class StructureAnalyzerTests
{
    private const ulong Seed = 42;
    private const int RoundTripPatients = 2000;
    private const int GridSize = 4001;
    private const string HospitalProfile = "http://example.org/fhir/StructureDefinition/hospital";
    private const string EdProfile = "http://example.org/fhir/StructureDefinition/ed";
    private const string IcuProfile = "http://example.org/fhir/StructureDefinition/icu";
    private const string PatientProfile = "http://example.org/fhir/StructureDefinition/patient";

    private static readonly Lazy<RoundTrip> Golden = new(() => RoundTrip.Of(EngineRuns.GoldenModel, RoundTripPatients, new LearnOptions()));

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenStaysPerPatientMedianAndP90WithinOneOfTheModel()
    {
        // Arrange
        RoundTrip roundTrip = Golden.Value;

        // Act
        TopologySection generating = roundTrip.Generating.Topology;
        TopologySection learned = roundTrip.Learned.Topology;

        // Assert
        StayCountAt(learned.StaysPerPatient, 0.5).ShouldBe(StayCountAt(generating.StaysPerPatient, 0.5), 1);
        StayCountAt(learned.StaysPerPatient, 0.9).ShouldBe(StayCountAt(generating.StaysPerPatient, 0.9), 1);
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenLosDistributionWithinKsPointZeroFiveOfTheModel()
    {
        // Arrange
        RoundTrip roundTrip = Golden.Value;

        // Act
        double distance = Ks(roundTrip.Generating.Topology.LosDays, roundTrip.Learned.Topology.LosDays);

        // Assert
        distance.ShouldBeLessThanOrEqualTo(0.05);
        roundTrip.LearnedJson["topology"]!["losDays"]!["knots"]!.AsArray().Count.ShouldBe(33);
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenEdAndIcuSharesWithinPointZeroThreeOfTheModel()
    {
        // Arrange
        RoundTrip roundTrip = Golden.Value;

        // Act
        TopologySection generating = roundTrip.Generating.Topology;
        TopologySection learned = roundTrip.Learned.Topology;

        // Assert
        learned.EdShare.ShouldBe(generating.EdShare, 0.03);
        learned.IcuShare.ShouldBe(generating.IcuShare, 0.03);
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenPopulationMatchesTheModel()
    {
        // Arrange
        RoundTrip roundTrip = Golden.Value;

        // Act
        PopulationSection generating = roundTrip.Generating.Population;
        PopulationSection learned = roundTrip.Learned.Population;

        // Assert
        Ks(generating.BirthYear, learned.BirthYear).ShouldBeLessThanOrEqualTo(0.05);
        Ks(generating.AgeAtFirstAdmission, learned.AgeAtFirstAdmission).ShouldBeLessThanOrEqualTo(0.05);
        learned.DeceasedShare.ShouldBe(generating.DeceasedShare, 0.03);
        learned.Gender.Family.ShouldBe("categorical");
        AssertWeights(learned.Gender, generating.Gender, ["female", "male", "other", "unknown"]);
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenAdmitSourceAndDischargeDispositionMatchTheModelOverEveryWeightedCode()
    {
        // Arrange
        RoundTrip roundTrip = Golden.Value;

        // Act
        TopologySection generating = roundTrip.Generating.Topology;
        TopologySection learned = roundTrip.Learned.Topology;

        // Assert
        AssertWeights(learned.AdmitSource!, generating.AdmitSource!, EncounterTerminology.WeightedAdmitSources);
        AssertWeights(learned.DischargeDisposition!, generating.DischargeDisposition!, EncounterTerminology.WeightedDischargeDispositions);
        ((long)roundTrip.LearnedJson["support"]!["topology"]!["unrecognizedCodes"]!).ShouldBe(0);
    }

    [Fact]
    public void GivenCorpusWithinOneFacility_WhenLearned_ThenPatientsPerFacilityOmittedAndOneFacilityCounted()
    {
        // Arrange
        RoundTrip roundTrip = Golden.Value;

        // Act
        JsonObject learned = roundTrip.LearnedJson;

        // Assert
        learned["topology"]!["patientsPerFacility"].ShouldBeNull("2,000 patients fill less than one facility of 5,000.");
        ((int)learned["support"]!["topology"]!["facilities"]!).ShouldBe(1);
        ((string)learned["support"]!["topology"]!["note"]!).ShouldContain("icuLosDays");
    }

    [Fact]
    public void GivenPatientsWithoutStays_WhenLearned_ThenPopulationUnchangedAndTheyAreCounted()
    {
        // Arrange
        EffectiveModel model = EngineRuns.GoldenModel;
        InMemoryResourceWriter writer = EngineRuns.Generate(model, Seed, 0, 200);
        List<CorpusRecord> records = [.. ResourceKinds.All.SelectMany(info => writer.Get(info.Kind).Select((json, line) => new CorpusRecord(FileOf(info.Kind), line + 1, json)))];
        string profile = model.Model.Canonicals["patientProfile"];
        IEnumerable<CorpusRecord> extra = Enumerable.Range(0, 30).Select(i => new CorpusRecord("extra.ndjson", i + 1, Encoding.UTF8.GetBytes(
            $$"""{"resourceType":"Patient","id":"extra-{{i}}","meta":{"profile":["{{profile}}"]},"gender":"other","birthDate":"1990-01-01","deceasedBoolean":true}""")));

        // Act
        JsonObject alone = JsonNode.Parse(LearnRecords(model, records))!.AsObject();
        JsonObject withExtra = JsonNode.Parse(LearnRecords(model, records.Concat(extra)))!.AsObject();

        // Assert
        withExtra["population"]!.ToJsonString().ShouldBe(alone["population"]!.ToJsonString());
        ((int)withExtra["support"]!["population"]!["patientsWithoutStays"]!).ShouldBe(30);
        ((int)alone["support"]!["population"]!["patientsWithoutStays"]!).ShouldBe(0);
    }

    [Fact]
    public void GivenThirtyThreePatientsAtThresholdTen_WhenLearned_ThenFourKnotsEachTheMeanOfTenValues()
    {
        // Arrange: patient i has one stay of i days, so no two values coincide and every mean of ten is a half day.
        List<string> lines = [];
        var admit = new DateTime(2150, 1, 1, 8, 0, 0, DateTimeKind.Unspecified);
        for (int i = 1; i <= 33; i++)
        {
            // Every discharge is in January or February, so the US-Eastern offset stays -05:00.
            string discharge = admit.AddDays(i).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + "-05:00";
            lines.Add(Patient($"p{i}", "female", "2080-06-01"));
            lines.Add(Encounter(HospitalProfile, $"h{i}", $"p{i}", "2150-01-01T08:00:00-05:00", discharge));
        }

        // Act
        JsonObject learned = LearnLines([.. lines], new LearnOptions(MinPatientsPerCell: 10));

        // Assert
        learned["topology"]!["losDays"]!["knots"]!.AsArray().Select(knot => (double)knot!).ShouldBe([5.5, 11.5, 22.5, 28.5]);
        learned["population"]!["birthYear"]!["knots"]!.AsArray().Count.ShouldBe(4);
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenTimelineMatchesTheModel()
    {
        // Arrange
        RoundTrip roundTrip = Golden.Value;

        // Act
        TimelineSection generating = roundTrip.Generating.Timeline;
        TimelineSection learned = roundTrip.Learned.Timeline;

        // Assert
        ((string)roundTrip.LearnedJson["timeline"]!["timeZone"]!).ShouldBe("us-eastern");
        ((long)roundTrip.LearnedJson["support"]!["timeline"]!["timeZoneMismatches"]!).ShouldBe(0);
        Ks(generating.InterAdmissionGapDays, learned.InterAdmissionGapDays).ShouldBeLessThanOrEqualTo(0.06);
        Ks(generating.EdToAdmissionHours, learned.EdToAdmissionHours).ShouldBeLessThanOrEqualTo(0.05);
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenLayerMergesOverTheDefaultModelWithTheLearnedValues()
    {
        // Arrange
        RoundTrip roundTrip = Golden.Value;

        // Act
        // Panels are learned for the generating (golden) model's panel definitions, which differ from the default's.
        JsonObject layer = roundTrip.LearnedJson.DeepClone().AsObject();
        layer.Remove("panels");
        EffectiveModel loaded = ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("learned", layer)]);

        // Assert
        loaded.Model.Topology.EdShare.ShouldBe(roundTrip.Learned.Topology.EdShare);
        loaded.Model.Topology.LosDays.Knots.ShouldBe(roundTrip.Learned.Topology.LosDays.Knots);
        loaded.Model.Topology.LosBins.Keys.ShouldBe(["long", "medium", "short"]);
        loaded.Model.Population.DeceasedShare.ShouldBe(roundTrip.Learned.Population.DeceasedShare);
        loaded.Model.Timeline.EdToAdmissionHours.Knots.ShouldBe(roundTrip.Learned.Timeline.EdToAdmissionHours.Knots);
        ((long)roundTrip.LearnedJson["support"]!["topology"]!["unlinkedEncounters"]!).ShouldBe(0);
        ((long)roundTrip.LearnedJson["support"]!["topology"]!["untimedStays"]!).ShouldBe(0);
        ((long)roundTrip.LearnedJson["support"]!["population"]!["patients"]!).ShouldBe(RoundTripPatients);
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenNoIdentifierOrReferenceIsEmitted()
    {
        // Arrange
        string json = Golden.Value.LearnedJson.ToJsonString();

        // Act / Assert
        json.ShouldNotContain("Patient/");
        json.ShouldNotContain("Encounter/");
        json.ShouldNotContain("Organization/");
        json.ShouldNotContain("ignixa.dev");
    }

    [Fact]
    public void GivenFacilitiesOfOneHundredPatients_WhenLearned_ThenPatientsPerFacilityIsOneHundred()
    {
        // Arrange
        EffectiveModel model = EngineRuns.Patched("""{"topology":{"patientsPerFacility":100}}""");

        // Act
        JsonObject learned = Learn(model, 450, new LearnOptions());

        // Assert
        ((int)learned["topology"]!["patientsPerFacility"]!).ShouldBe(100);
        ((long)learned["support"]!["topology"]!["suppressedCells"]!).ShouldBe(0, "The last facility has 50 patients.");
    }

    [Fact]
    public void GivenGenderRarerThanTheCellThreshold_WhenLearned_ThenItsCellIsSuppressedAndCounted()
    {
        // Arrange
        EffectiveModel model = EngineRuns.Patched("""{"population":{"gender":{"family":"categorical","weights":{"female":0.48,"male":0.5,"other":0.02}}}}""");
        const int Patients = 600;
        int others = EngineRuns.Parse(EngineRuns.Generate(model, Seed, 0, Patients), ResourceKind.Patient)
            .Count(patient => (string?)patient["gender"] == "other");
        others.ShouldBeGreaterThan(0);

        // Act
        JsonObject atThreshold = Learn(model, Patients, new LearnOptions(MinPatientsPerCell: others));
        JsonObject aboveThreshold = Learn(model, Patients, new LearnOptions(MinPatientsPerCell: others + 1));

        // Assert
        atThreshold["population"]!["gender"]!["weights"]!["other"]!.GetValue<double>().ShouldBeGreaterThan(0);
        ((long)atThreshold["support"]!["population"]!["suppressedCells"]!).ShouldBe(0);
        aboveThreshold["population"]!["gender"]!["weights"]!["other"]!.GetValue<double>().ShouldBe(0);
        ((long)aboveThreshold["support"]!["population"]!["suppressedCells"]!).ShouldBe(1);
        aboveThreshold["population"]!["gender"]!["weights"]!.AsObject().Select(weight => weight.Key).ShouldBe(["female", "male", "other", "unknown"]);
    }

    [Fact]
    public void GivenCorpusThinnerThanTheCellThreshold_WhenLearned_ThenEveryLearnedCellIsSuppressedAndCounted()
    {
        // Arrange
        EffectiveModel model = EngineRuns.GoldenModel;

        // Act
        JsonObject learned = Learn(model, 5, new LearnOptions(MinPatientsPerCell: 10));

        // Assert
        learned["population"].ShouldBeNull();
        learned["timeline"]!.AsObject().Select(property => property.Key).ShouldBe(["timeZone"]);
        learned["topology"]!.AsObject().Select(property => property.Key).ShouldBe(["losBins"]);
        // Seed 42's first five patients: 3 female and 2 male, 1 deceased; two have two stays; three stays arrive through
        // the ED and one has an ICU stay; non-ED stays are all admitted "mp"; dispositions are "home" (4 patients),
        // "snf" (1) and "exp" (1, not weighted); all in one facility.
        // population: birthYear, ageAtFirstAdmission, gender female and male, deceasedShare.
        ((long)learned["support"]!["population"]!["suppressedCells"]!).ShouldBe(5);
        // timeline: interAdmissionGapDays, edToAdmissionHours.
        ((long)learned["support"]!["timeline"]!["suppressedCells"]!).ShouldBe(2);
        // topology: staysPerPatient, losDays, edShare, icuShare, icuLosDays, admitSource mp, disposition home and snf, the facility.
        ((long)learned["support"]!["topology"]!["suppressedCells"]!).ShouldBe(9);
        ((long)learned["support"]!["population"]!["patients"]!).ShouldBe(5);
        ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("learned", learned)]).Model.Topology.EdShare.ShouldBe(0.6);
    }

    [Fact]
    public void GivenSameRecordsShuffledAcrossFiles_WhenLearned_ThenIdenticalModel()
    {
        // Arrange
        EffectiveModel model = EngineRuns.FaultPatched("""{"topology":{"patientsPerFacility":50}}""");
        List<(ResourceKind Kind, byte[] Json)> records = [];
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, 300);
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            records.AddRange(writer.Get(info.Kind).Select(json => (info.Kind, json)));
        }

        // Deterministic shuffle: order by a mix of the original position.
        (ResourceKind Kind, byte[] Json)[] shuffled =
            [.. records.Select((record, index) => (Record: record, Order: StableHash.Mix((ulong)index + 7))).OrderBy(pair => pair.Order).Select(pair => pair.Record)];

        // Act
        string inOrder = LearnRecords(model, records.Select((record, line) => new CorpusRecord(FileOf(record.Kind), line + 1, record.Json)));
        string outOfOrder = LearnRecords(model, shuffled.Select((record, line) => new CorpusRecord($"part-{line % 3}.ndjson", line + 1, record.Json)));

        // Assert
        outOfOrder.ShouldBe(inOrder);
        inOrder.ShouldContain("\"population\"");
        inOrder.ShouldContain("\"interAdmissionGapDays\"");
        inOrder.ShouldContain("\"staysPerPatient\"");
    }

    [Fact]
    public void GivenOneEncounterWrittenInUtc_WhenLearned_ThenTimeZoneOmittedAndMismatchReported()
    {
        // Arrange
        EffectiveModel model = EngineRuns.GoldenModel;
        InMemoryResourceWriter writer = EngineRuns.Generate(model, Seed, 0, 40);
        bool rewritten = false;
        IEnumerable<CorpusRecord> records = ResourceKinds.All.SelectMany(info => writer.Get(info.Kind).Select((json, line) =>
        {
            if (info.Kind == ResourceKind.HospitalEncounter && !rewritten)
            {
                rewritten = true;
                json = Encoding.UTF8.GetBytes(RewriteFirstOffsetAsUtc(Encoding.UTF8.GetString(json)));
            }

            return new CorpusRecord(FileOf(info.Kind), line + 1, json);
        }));

        // Act
        JsonObject learned = JsonNode.Parse(LearnRecords(model, records))!.AsObject();

        // Assert
        learned["timeline"]!["timeZone"].ShouldBeNull();
        ((long)learned["support"]!["timeline"]!["timeZoneMismatches"]!).ShouldBe(1);
        learned["timeline"]!["edToAdmissionHours"].ShouldNotBeNull();
    }

    [Fact]
    public void GivenEncountersWithoutTimesOrHospitalStay_WhenLearned_ThenCountedAsUntimedAndUnlinked()
    {
        // Arrange
        string[] lines =
        [
            Patient("p", "female", "2080-06-01"),
            Encounter(HospitalProfile, "h1", "p", "2150-01-01T08:00:00-05:00", "2150-01-03T08:00:00-05:00"),
            Encounter(HospitalProfile, "h2", "p", "2150-03-01", "2150-03-04"),
            Encounter(EdProfile, "e1", "p", "2150-01-01T02:00:00-05:00", "2150-01-01T08:00:00-05:00", partOf: "Encounter/h1"),
            Encounter(EdProfile, "e2", "p", "2150-05-01T02:00:00-04:00", "2150-05-01T08:00:00-04:00"),
            Encounter(IcuProfile, "i1", "p", "2150-01-02T08:00:00-05:00", "2150-01-02T20:00:00-05:00", partOf: "Encounter/missing"),

            // A timed stay whose ED visit is date-only: its arrival is unknown but its length is not.
            Encounter(HospitalProfile, "h3", "p", "2150-06-01T08:00:00-04:00", "2150-06-05T08:00:00-04:00"),
            Encounter(EdProfile, "e3", "p", "2150-06-01", "2150-06-01T08:00:00-04:00", partOf: "Encounter/h3"),
        ];

        // Act
        JsonObject learned = LearnLines(lines, new LearnOptions(MinPatientsPerCell: 1));

        // Assert
        JsonNode support = learned["support"]!["topology"]!;
        ((long)support["unlinkedEncounters"]!).ShouldBe(2);
        ((long)support["untimedStays"]!).ShouldBe(2);
        ((double)learned["topology"]!["edShare"]!).ShouldBe(0.6667);
        ((double)learned["topology"]!["icuShare"]!).ShouldBe(0);

        // One patient at threshold 1 gives two knots, each a single value.
        learned["topology"]!["losDays"]!["knots"]!.AsArray().Select(knot => (double)knot!).ShouldBe([2.0, 4.0]);
        learned["topology"]!["staysPerPatient"]!["knots"]!.AsArray().Select(knot => (double)knot!).ShouldBe([3.0, 3.0]);
        learned["timeline"]!["interAdmissionGapDays"].ShouldBeNull("A patient with an untimed stay has no known gaps.");
        learned["timeline"]!["edToAdmissionHours"]!["knots"]!.AsArray().Select(knot => (double)knot!).ShouldBe([6.0, 6.0]);
    }

    [Theory]
    [InlineData("2150-13-01T08:00:00-05:00")]
    [InlineData("2150-02-30")]
    [InlineData("yesterday")]
    [InlineData("2150-01-01T08:00:00")]
    public void GivenEncounterPeriodThatIsNotAFhirDateTime_WhenObserved_ThenInvalidDataExceptionWithoutTheValue(string start)
    {
        // Arrange
        var learner = new ModelLearner(ProfileMap(), new LearnOptions());

        // Act
        var exception = Should.Throw<InvalidDataException>(() =>
            learner.Observe(new CorpusRecord("encounters.ndjson", 3, Encoding.UTF8.GetBytes(Encounter(HospitalProfile, "h", "p", start, "2150-01-03T08:00:00-05:00")))));

        // Assert
        exception.Message.ShouldStartWith("encounters.ndjson:3: ");
        exception.Message.ShouldContain("period.start");
        exception.Message.ShouldNotContain(start);
    }

    [Fact]
    public void GivenEncounterEndingBeforeItStarts_WhenObserved_ThenInvalidDataException()
    {
        // Arrange
        var learner = new ModelLearner(ProfileMap(), new LearnOptions());
        string line = Encounter(HospitalProfile, "h", "p", "2150-01-03T08:00:00-05:00", "2150-01-01T08:00:00-05:00");

        // Act / Assert
        Should.Throw<InvalidDataException>(() => learner.Observe(new CorpusRecord("encounters.ndjson", 1, Encoding.UTF8.GetBytes(line))))
            .Message.ShouldContain("period.end");
    }

    [Theory]
    [InlineData("""
        "deceasedDateTime":"soon"
        """)]
    [InlineData("""
        "deceasedDateTime":2150
        """)]
    [InlineData("""
        "deceasedBoolean":"yes"
        """)]
    public void GivenPatientWithMalformedDeceasedValue_WhenObserved_ThenInvalidDataException(string deceased)
    {
        // Arrange
        var learner = new ModelLearner(ProfileMap(), new LearnOptions());
        string line = $$$"""{"resourceType":"Patient","id":"p","meta":{"profile":["{{{PatientProfile}}}"]},{{{deceased}}}}""";

        // Act / Assert
        Should.Throw<InvalidDataException>(() => learner.Observe(new CorpusRecord("patients.ndjson", 1, Encoding.UTF8.GetBytes(line))))
            .Message.ShouldContain("deceased");
    }

    // Every code of the closed set is written; codes the generating model weights match within 0.03 after normalizing,
    // and the others are 0.
    private static void AssertWeights(DistributionSpec learned, DistributionSpec generating, IEnumerable<string> codes)
    {
        learned.Weights!.Keys.ShouldBe([.. codes.Order(StringComparer.Ordinal)]);
        double total = generating.Weights!.Values.Sum();
        foreach (string code in learned.Weights.Keys)
        {
            learned.Weights[code].ShouldBe(generating.Weights.GetValueOrDefault(code) / total, 0.03, code);
        }
    }

    private static double StayCountAt(DistributionSpec spec, double u) =>
        Math.Round(DistributionFactory.Create(spec, "$").Sample(u), MidpointRounding.AwayFromZero);

    // KS distance between two distributions, each represented by its values on an even grid of probabilities.
    private static double Ks(DistributionSpec first, DistributionSpec second) =>
        SampleStatistics.KolmogorovSmirnov(Grid(first), Grid(second));

    private static double[] Grid(DistributionSpec spec)
    {
        IDistribution distribution = DistributionFactory.Create(spec, "$");
        return [.. Enumerable.Range(0, GridSize).Select(i => distribution.Sample((i + 0.5) / GridSize))];
    }

    private static JsonObject Learn(EffectiveModel model, long patients, LearnOptions options)
    {
        var learner = new ModelLearner(KindMap.ForEngine(model), options, model.Model);
        var writer = new LearningResourceWriter(learner);
        CohortEngine engine = CohortEngine.Create(model, new EngineOptions(Seed));
        int patientsPerFacility = model.Model.Topology.PatientsPerFacility;
        for (long i = 0; i < patients; i++)
        {
            if (i % patientsPerFacility == 0)
            {
                engine.GenerateReference(i / patientsPerFacility, writer);
            }

            engine.GeneratePatient(i, writer);
        }

        return learner.Complete();
    }

    private static string LearnRecords(EffectiveModel model, IEnumerable<CorpusRecord> records)
    {
        var learner = new ModelLearner(KindMap.ForEngine(model), new LearnOptions(), model.Model);
        foreach (CorpusRecord record in records)
        {
            learner.Observe(record);
        }

        return learner.Complete().ToJsonString();
    }

    private static JsonObject LearnLines(string[] lines, LearnOptions options)
    {
        var learner = new ModelLearner(ProfileMap(), options);
        for (int i = 0; i < lines.Length; i++)
        {
            learner.Observe(new CorpusRecord("corpus.ndjson", i + 1, Encoding.UTF8.GetBytes(lines[i])));
        }

        return learner.Complete();
    }

    private static string FileOf(ResourceKind kind) => $"{ResourceKinds.Get(kind).PathSegment}.ndjson";

    // Replaces the offset of period.start (yyyy-MM-ddTHH:mm:ss±hh:mm, offset at 19) with +00:00, keeping the wall-clock
    // text: the instant moves and its offset no longer matches the rule.
    private static string RewriteFirstOffsetAsUtc(string json)
    {
        const string PeriodStart = "\"period\":{\"start\":\"";
        int start = json.IndexOf(PeriodStart, StringComparison.Ordinal);
        start.ShouldBeGreaterThan(0);
        int offset = start + PeriodStart.Length + 19;
        return string.Concat(json.AsSpan(0, offset), "+00:00", json.AsSpan(offset + 6));
    }

    private static KindMap ProfileMap() => KindMap.Parse(Encoding.UTF8.GetBytes($$$"""
        {"byProfile":{"{{{HospitalProfile}}}":"HospitalEncounter","{{{EdProfile}}}":"EdEncounter","{{{IcuProfile}}}":"IcuEncounter","{{{PatientProfile}}}":"Patient"}}
        """));

    private static string Patient(string id, string gender, string birthDate) =>
        $$"""{"resourceType":"Patient","id":"{{id}}","meta":{"profile":["{{PatientProfile}}"]},"gender":"{{gender}}","birthDate":"{{birthDate}}"}""";

    private static string Encounter(string profile, string id, string patient, string start, string end, string? partOf = null)
    {
        string partOfProperty = partOf is null ? string.Empty : $$""","partOf":{"reference":"{{partOf}}"}""";
        return $$$"""{"resourceType":"Encounter","id":"{{{id}}}","meta":{"profile":["{{{profile}}}"]},"subject":{"reference":"Patient/{{{patient}}}"},"period":{"start":"{{{start}}}","end":"{{{end}}}"}{{{partOfProperty}}}}""";
    }

    private sealed record RoundTrip(CohortModel Generating, JsonObject LearnedJson, CohortModel Learned)
    {
        public static RoundTrip Of(EffectiveModel model, long patients, LearnOptions options)
        {
            JsonObject learned = Learn(model, patients, options);

            // Merged over the generating model so every learned distribution is read exactly as the engine would read it.
            CohortModel merged = EngineRuns.Patched(learned.ToJsonString()).Model;
            return new RoundTrip(model.Model, learned, merged);
        }
    }
}
