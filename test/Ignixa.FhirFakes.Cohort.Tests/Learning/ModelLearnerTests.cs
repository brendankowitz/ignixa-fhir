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
using Ignixa.FhirFakes.DataQuality;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

public class ModelLearnerTests
{
    private const string Source = "corpus/part-1.ndjson";
    private const string LabProfile = "http://example.org/fhir/StructureDefinition/lab-result";

    private static readonly KindMap EmptyMap = KindMap.Parse("{}"u8);

    [Fact]
    public void GivenRecordsNoKindMapResolves_WhenCompleted_ThenUnresolvedRecordsCountedPerResourceType()
    {
        // Arrange
        var learner = new ModelLearner(EmptyMap, new LearnOptions());
        learner.Observe(Record(1, """{"resourceType":"Observation","subject":{"reference":"Patient/a"}}"""));
        learner.Observe(Record(2, """{"resourceType":"Patient","id":"a"}"""));
        learner.Observe(Record(3, """{"resourceType":"Observation","subject":{"reference":"Patient/b"}}"""));

        // Act
        JsonObject model = learner.CompleteExact();

        // Assert
        JsonNode support = model["support"]!;
        ((long)support["unresolvedRecords"]!).ShouldBe(3);
        support["unresolvedRecordsByResourceType"]!.ToJsonString().ShouldBe("""{"Observation":2,"Patient":1}""");
        ((long)support["records"]!).ShouldBe(3);
        ((long)support["patients"]!).ShouldBe(2);
    }

    [Theory]
    [InlineData("""{"resourceType":"Patient",""", "not valid JSON")]
    [InlineData("", "not valid JSON")]
    [InlineData("""{"resourceType":"Patient"} {}""", "not valid JSON")]
    [InlineData("""[{"resourceType":"Patient"}]""", "JSON object")]
    [InlineData("\"Patient\"", "JSON object")]
    [InlineData("""{"id":"a"}""", "resourceType")]
    [InlineData("""{"resourceType":7}""", "resourceType")]
    [InlineData("""{"resourceType":"not a type"}""", "resourceType")]
    [InlineData("""{"resourceType":"Observation","meta":{"profile":"http://example.org/p"}}""", "meta.profile")]
    public void GivenLineThatIsNotAResource_WhenObserved_ThenInvalidDataExceptionStartsWithSourceAndLine(string json, string reason)
    {
        // Arrange
        var learner = new ModelLearner(EmptyMap, new LearnOptions());

        // Act
        var exception = Should.Throw<InvalidDataException>(() => learner.Observe(Record(7, json)));

        // Assert
        exception.Message.ShouldStartWith($"{Source}:7: ");
        exception.Message.ShouldContain(reason);
        ((long)learner.CompleteExact()["support"]!["records"]!).ShouldBe(0, "A rejected line leaves the learner unchanged.");
    }

    [Fact]
    public void GivenEngineCorpusOfFiftyPatientsAndEngineKindMap_WhenLearned_ThenEveryRecordResolvesAndModelLoaderAcceptsTheLayer()
    {
        // Arrange
        EffectiveModel engineModel = ModelLoader.LoadDefault();
        KindMap kinds = KindMap.ForEngine(engineModel);
        var learner = new ModelLearner(kinds, new LearnOptions());
        var census = new RecordingAnalyzer("census");
        var censusLearner = new ModelLearner(kinds, new LearnOptions(), [census]);
        var writer = new LearningResourceWriter(learner, censusLearner);
        CohortEngine engine = CohortEngine.Create(engineModel, new EngineOptions(Seed: 42));
        var ledger = new RecordingFaultLedger();

        // Act
        engine.GenerateReference(0, writer);
        for (long i = 0; i < 50; i++)
        {
            engine.GeneratePatient(i, writer, ledger);
        }

        JsonObject learned = learner.CompleteExact();
        EffectiveModel loaded = ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("learned", learned)]);
        JsonObject censusModel = censusLearner.CompleteExact();

        // Assert
        JsonNode support = learned["support"]!;
        ((long)support["unresolvedRecords"]!).ShouldBe(0);
        ((long)support["records"]!).ShouldBe(writer.Records);
        ((long)support["patients"]!).ShouldBe(50);
        ((int)learned["modelVersion"]!).ShouldBe(1);
        ((string)learned["flavor"]!).ShouldBe(CohortInfo.FlavorName);
        loaded.Model.Support["basis"].GetString().ShouldBe("learned");
        ((long)censusModel["support"]!["census"]!["patients"]!).ShouldBe(50);
        // The default model's exact duplicates are counted as faults and reach no analyzer.
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            int copies = ledger.Records.Count(record => record.Kind == info.Kind && record.Fault is FaultKind.ExactDuplicate);
            ((long?)censusModel["census"]![info.Name] ?? 0).ShouldBe(writer.Written(info.Kind) - copies, info.Name);
        }

        ((long)support["messiness"]!["copies"]!).ShouldBe(ledger.Records.Count(record => record.Fault is FaultKind.ExactDuplicate));
    }

    [Fact]
    public void GivenRecordsAnalyzersObserve_WhenCompleted_ThenEachSectionHasItsSupportRecord()
    {
        // Arrange
        var analyzer = new RecordingAnalyzer("labs");
        var learner = new ModelLearner(LabMap(), new LearnOptions(), [analyzer]);
        learner.Observe(Record(1, LabObservation("a")));
        learner.Observe(Record(2, LabObservation("a")));
        learner.Observe(Record(3, LabObservation("b")));
        learner.Observe(Record(4, """{"resourceType":"Patient","id":"a"}"""));

        // Act
        JsonObject model = learner.CompleteExact();

        // Assert
        analyzer.Observed.ShouldBe([ResourceKind.LabObservation, ResourceKind.LabObservation, ResourceKind.LabObservation]);
        model["support"]!["labs"]!.ToJsonString().ShouldBe("""{"patients":2,"records":3,"suppressedCells":0}""");
        ((long)model["support"]!["unresolvedRecords"]!).ShouldBe(1);
    }

    [Fact]
    public void GivenRecordInAFileTheMapNames_WhenObserved_ThenResolvedByFileStemWithoutDirectoryOrExtensions()
    {
        // Arrange
        var analyzer = new RecordingAnalyzer("labs");
        var learner = new ModelLearner(KindMap.Parse("""{"byFile":{"lab-results":"LabObservation"}}"""u8), new LearnOptions(), [analyzer]);

        // Act
        learner.Observe(new CorpusRecord("corpus/2024/lab-results.ndjson.gz", 1, Utf8("""{"resourceType":"Observation"}""")));
        learner.Observe(new CorpusRecord(@"C:\corpus\lab-results.ndjson", 1, Utf8("""{"resourceType":"Observation"}""")));
        learner.Observe(new CorpusRecord("lab-results.json", 1, Utf8("""{"resourceType":"Observation"}""")));
        learner.Observe(new CorpusRecord("lab-results-old.ndjson", 1, Utf8("""{"resourceType":"Observation"}""")));

        // Assert
        analyzer.Observed.Count.ShouldBe(3);
        ((long)learner.CompleteExact()["support"]!["unresolvedRecords"]!).ShouldBe(1);
    }

    [Fact]
    public void GivenSameRecordsInAnotherOrder_WhenLearned_ThenIdenticalModel()
    {
        // Arrange
        string[] lines =
        [
            LabObservation("a"),
            LabObservation("b"),
            """{"resourceType":"Patient","id":"a"}""",
            """{"resourceType":"Encounter","subject":{"reference":"Patient/c"}}""",
            """{"resourceType":"Condition","subject":{"reference":"Patient/a"}}""",
        ];

        // Act
        string forward = Learn(lines);
        string backward = Learn([.. Enumerable.Reverse(lines)]);

        // Assert
        backward.ShouldBe(forward);
    }

    [Fact]
    public void GivenAnalyzerWritesKeysOutOfOrder_WhenCompleted_ThenEveryObjectKeyIsOrdinalSorted()
    {
        // Arrange
        var learner = new ModelLearner(LabMap(), new LearnOptions(), [new RecordingAnalyzer("labs"), new RecordingAnalyzer("census")]);
        learner.Observe(Record(1, LabObservation("a")));
        learner.Observe(Record(2, """{"resourceType":"Patient","id":"a"}"""));

        // Act
        JsonObject model = learner.CompleteExact();

        // Assert
        AssertSorted(model);
        model.Select(property => property.Key).ShouldBe(["census", "flavor", "labs", "modelVersion", "support"]);
    }

    [Fact]
    public void GivenAnalyzersRegisteredInOrder_WhenCompleted_ThenCompletedInRegistrationOrder()
    {
        // Arrange
        List<string> completions = [];
        var learner = new ModelLearner(
            EmptyMap,
            new LearnOptions(),
            [new RecordingAnalyzer("zeta", completions), new RecordingAnalyzer("alpha", completions), new RecordingAnalyzer("mid", completions)]);

        // Act
        learner.CompleteExact();

        // Assert
        completions.ShouldBe(["zeta", "alpha", "mid"]);
    }

    [Fact]
    public void GivenAnalyzerThatOmitsItsSupport_WhenCompleted_ThenInvalidOperationException()
    {
        // Arrange
        var learner = new ModelLearner(EmptyMap, new LearnOptions(), [new RecordingAnalyzer("labs", writeSupport: false)]);

        // Act
        var exception = Should.Throw<InvalidOperationException>(() => learner.CompleteExact());

        // Assert
        exception.Message.ShouldContain("'labs'");
        Should.Throw<InvalidOperationException>(() => learner.CompleteExact()).Message.ShouldContain("faulted");
    }

    [Fact]
    public void GivenAnalyzerRejectsAResource_WhenObserved_ThenInvalidDataExceptionPrefixedWithSourceAndLine()
    {
        // Arrange
        var analyzer = new RecordingAnalyzer("labs") { Fault = _ => new InvalidDataException("valueQuantity.value is not a number.") };
        var learner = new ModelLearner(LabMap(), new LearnOptions(), [analyzer]);

        // Act
        var exception = Should.Throw<InvalidDataException>(() => learner.Observe(Record(12, LabObservation("a"))));

        // Assert
        exception.Message.ShouldBe($"{Source}:12: valueQuantity.value is not a number.");
        Should.Throw<InvalidOperationException>(() => learner.CompleteExact()).Message.ShouldContain("faulted");
    }

    [Fact]
    public void GivenAnalyzerFailsWithANonDataException_WhenObserved_ThenLearnerInternalExceptionLocatesItWithoutItsMessage()
    {
        // Arrange
        var original = new InvalidOperationException("The requested operation requires an element of type 'Number', but the target element has type 'String' (value 'patient-secret').");
        var analyzer = new RecordingAnalyzer("labs") { Fault = _ => original };
        var learner = new ModelLearner(LabMap(), new LearnOptions(), [analyzer]);

        // Act
        var exception = Should.Throw<LearnerInternalException>(() => learner.Observe(Record(12, LabObservation("a"))));

        // Assert
        exception.Message.ShouldBe($"analyzer 'labs' observing {Source}:12 failed with an internal error (InvalidOperationException).");
        exception.Message.ShouldNotContain("patient-secret");
        exception.InnerException.ShouldBeSameAs(original);
        Should.Throw<InvalidOperationException>(() => learner.CompleteExact()).Message.ShouldContain("faulted");
    }

    [Theory]
    [InlineData(typeof(System.Text.Json.JsonException))]
    [InlineData(typeof(FormatException))]
    public void GivenAnalyzerFailsWithADataException_WhenObserved_ThenInvalidDataExceptionLocatesItWithoutItsMessage(Type type)
    {
        // Arrange
        var original = (Exception)Activator.CreateInstance(type, "value 'patient-secret' is malformed")!;
        var analyzer = new RecordingAnalyzer("labs") { Fault = _ => original };
        var learner = new ModelLearner(LabMap(), new LearnOptions(), [analyzer]);

        // Act
        var exception = Should.Throw<InvalidDataException>(() => learner.Observe(Record(12, LabObservation("a"))));

        // Assert
        exception.Message.ShouldBe($"{Source}:12: analyzer 'labs' failed ({type.Name}).");
        exception.InnerException.ShouldBeSameAs(original);
    }

    [Fact]
    public void GivenAnalyzerFailsWhileCompletingWithANonDataException_WhenCompleted_ThenLearnerInternalExceptionNamesItWithoutItsMessageAndLearnerFaulted()
    {
        // Arrange
        var original = new ArgumentException("Value 'patient-secret' is out of range.");
        var analyzer = new RecordingAnalyzer("labs") { CompleteFault = original };
        var learner = new ModelLearner(EmptyMap, new LearnOptions(), [analyzer]);

        // Act
        var exception = Should.Throw<LearnerInternalException>(() => learner.CompleteExact());

        // Assert
        exception.Message.ShouldBe("analyzer 'labs' completing failed with an internal error (ArgumentException).");
        exception.InnerException.ShouldBeSameAs(original);
        Should.Throw<InvalidOperationException>(() => learner.CompleteExact()).Message.ShouldContain("faulted");
    }

    [Fact]
    public void GivenAnalyzerFailsWhileCompletingWithAFormatException_WhenCompleted_ThenInvalidDataExceptionNamesItWithoutItsMessage()
    {
        // Arrange
        var original = new FormatException("Value 'patient-secret' is malformed.");
        var analyzer = new RecordingAnalyzer("labs") { CompleteFault = original };
        var learner = new ModelLearner(EmptyMap, new LearnOptions(), [analyzer]);

        // Act
        var exception = Should.Throw<InvalidDataException>(() => learner.CompleteExact());

        // Assert
        exception.Message.ShouldBe("analyzer 'labs' failed while completing (FormatException).");
        exception.InnerException.ShouldBeSameAs(original);
    }

    [Fact]
    public void GivenAnalyzerRejectsTheCorpusWhileCompleting_WhenCompleted_ThenItsOwnMessageIsKept()
    {
        // Arrange
        var analyzer = new RecordingAnalyzer("labs") { CompleteFault = new InvalidDataException("No panel has a draw.") };
        var learner = new ModelLearner(EmptyMap, new LearnOptions(), [analyzer]);

        // Act / Assert
        Should.Throw<InvalidDataException>(() => learner.CompleteExact()).Message.ShouldBe("analyzer 'labs': No panel has a draw.");
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void GivenAnalyzerWritesANonFiniteNumber_WhenCompleted_ThenInvalidOperationExceptionNamesThePath(double value)
    {
        // Arrange
        var analyzer = new RecordingAnalyzer("labs") { AlsoWrite = output => output["labs"]!.AsObject()["share"] = value };
        var learner = new ModelLearner(EmptyMap, new LearnOptions(), [analyzer]);

        // Act
        var exception = Should.Throw<InvalidOperationException>(() => learner.CompleteExact());

        // Assert
        exception.Message.ShouldContain("$.labs.share");
        exception.Message.ShouldContain("non-finite");
    }

    [Theory]
    [InlineData("modelVersion")]
    [InlineData("population")]
    public void GivenAnalyzerWritesAnotherTopLevelProperty_WhenCompleted_ThenInvalidOperationExceptionAndLearnerFaulted(string property)
    {
        // Arrange
        var analyzer = new RecordingAnalyzer("labs") { AlsoWrite = output => output[property] = 2 };
        var learner = new ModelLearner(EmptyMap, new LearnOptions(), [analyzer]);

        // Act
        var exception = Should.Throw<InvalidOperationException>(() => learner.CompleteExact());

        // Assert
        exception.Message.ShouldContain($"'{property}'");
        Should.Throw<InvalidOperationException>(() => learner.CompleteExact()).Message.ShouldContain("faulted");
    }

    [Theory]
    [InlineData("records")]
    [InlineData("population")]
    public void GivenAnalyzerWritesAnotherSupportRecord_WhenCompleted_ThenInvalidOperationException(string property)
    {
        // Arrange
        var analyzer = new RecordingAnalyzer("labs") { AlsoWrite = output => output["support"]![property] = 0 };
        var learner = new ModelLearner(EmptyMap, new LearnOptions(), [analyzer]);

        // Act
        var exception = Should.Throw<InvalidOperationException>(() => learner.CompleteExact());

        // Assert
        exception.Message.ShouldContain($"support.{property}");
    }

    [Fact]
    public void GivenRecordStartingWithByteOrderMark_WhenObserved_ThenParsed()
    {
        // Arrange
        var analyzer = new RecordingAnalyzer("labs");
        var learner = new ModelLearner(LabMap(), new LearnOptions(), [analyzer]);
        byte[] json = [0xEF, 0xBB, 0xBF, .. Utf8(LabObservation("a"))];

        // Act
        learner.Observe(new CorpusRecord(Source, 1, json));

        // Assert
        analyzer.Observed.ShouldBe([ResourceKind.LabObservation]);
    }

    [Fact]
    public void GivenTwoMappedProfiles_WhenObserved_ThenFirstInArrayOrderWins()
    {
        // Arrange
        const string ChartProfile = "http://example.org/fhir/StructureDefinition/chart";
        KindMap map = KindMap.Parse(Utf8($$$"""
            {"byProfile":{"{{{LabProfile}}}":"LabObservation","{{{ChartProfile}}}":"IcuChartObservation"}}
            """));
        var analyzer = new RecordingAnalyzer("observations");
        var learner = new ModelLearner(map, new LearnOptions(), [analyzer]);

        // Act
        learner.Observe(Record(1, $$$"""{"resourceType":"Observation","meta":{"profile":["{{{ChartProfile}}}","{{{LabProfile}}}"]}}"""));
        learner.Observe(Record(2, $$$"""{"resourceType":"Observation","meta":{"profile":["{{{LabProfile}}}","{{{ChartProfile}}}"]}}"""));

        // Assert
        analyzer.Observed.ShouldBe([ResourceKind.IcuChartObservation, ResourceKind.LabObservation]);
    }

    [Theory]
    [InlineData("support")]
    [InlineData("modelVersion")]
    [InlineData("flavor")]
    [InlineData("")]
    public void GivenAnalyzerWithReservedSectionName_WhenLearnerCreated_ThenArgumentException(string section) =>
        Should.Throw<ArgumentException>(() => new ModelLearner(EmptyMap, new LearnOptions(), [new RecordingAnalyzer(section)]));

    [Fact]
    public void GivenTwoAnalyzersForOneSection_WhenLearnerCreated_ThenArgumentException() =>
        Should.Throw<ArgumentException>(() => new ModelLearner(EmptyMap, new LearnOptions(), [new RecordingAnalyzer("labs"), new RecordingAnalyzer("labs")]));

    [Fact]
    public void GivenCompletedLearner_WhenObservedOrCompletedAgain_ThenInvalidOperationException()
    {
        // Arrange
        var learner = new ModelLearner(EmptyMap, new LearnOptions());
        learner.CompleteExact();

        // Act / Assert
        Should.Throw<InvalidOperationException>(() => learner.Observe(Record(1, """{"resourceType":"Patient","id":"a"}""")));
        Should.Throw<InvalidOperationException>(() => learner.CompleteExact());
    }

    [Theory]
    [InlineData("Patient/a", true)]
    [InlineData("http://example.org/fhir/Patient/a", true)]
    [InlineData("Patient/a/_history/3", true)]
    [InlineData("Group/a", false)]
    [InlineData("urn:uuid:5b8c", false)]
    [InlineData("MyPatient/a", false)]
    public void GivenSubjectReference_WhenLearned_ThenOnlyPatientReferencesCountAsPatients(string reference, bool isPatient)
    {
        // Arrange
        var learner = new ModelLearner(EmptyMap, new LearnOptions());
        learner.Observe(Record(1, $$$"""{"resourceType":"Observation","subject":{"reference":"{{{reference}}}"}}"""));
        learner.Observe(Record(2, """{"resourceType":"MedicationDispense","patient":{"reference":"Patient/z"}}"""));
        learner.Observe(Record(3, """{"resourceType":"Observation","subject":{"reference":"Patient/z"}}"""));

        // Act
        JsonObject model = learner.CompleteExact();

        // Assert
        ((long)model["support"]!["patients"]!).ShouldBe(isPatient ? 2 : 1);
        ((long)model["support"]!["records"]!).ShouldBe(3);
    }

    [Fact]
    public void GivenOptions_WhenCompleted_ThenSupportRecordsTheCellThreshold() =>
        ((int)new ModelLearner(EmptyMap, new LearnOptions(MinPatientsPerCell: 25)).Complete()["support"]!["minPatientsPerCell"]!).ShouldBe(25);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void GivenNonPositiveCellThreshold_WhenOptionsCreated_ThenArgumentOutOfRangeException(int minimum)
    {
        // Act / Assert
        Should.Throw<ArgumentOutOfRangeException>(() => new LearnOptions(minimum));
        Should.Throw<ArgumentOutOfRangeException>(() => new LearnOptions { MinPatientsPerCell = minimum });
        Should.Throw<ArgumentOutOfRangeException>(() => new LearnOptions(25) with { MinPatientsPerCell = minimum });
    }

    [Fact]
    public void GivenValidCellThreshold_WhenSetWithWith_ThenApplied() =>
        (new LearnOptions() with { MinPatientsPerCell = 3 }).MinPatientsPerCell.ShouldBe(3);

    private static string Learn(string[] lines)
    {
        var learner = new ModelLearner(LabMap(), new LearnOptions(), [new RecordingAnalyzer("labs")]);
        for (int i = 0; i < lines.Length; i++)
        {
            learner.Observe(Record(i + 1, lines[i]));
        }

        return learner.CompleteExact().ToJsonString();
    }

    private static void AssertSorted(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject jsonObject:
                string[] keys = [.. jsonObject.Select(property => property.Key)];
                keys.ShouldBe([.. keys.Order(StringComparer.Ordinal)]);
                foreach ((_, JsonNode? value) in jsonObject)
                {
                    AssertSorted(value);
                }

                break;
            case JsonArray array:
                foreach (JsonNode? item in array)
                {
                    AssertSorted(item);
                }

                break;
        }
    }

    private static KindMap LabMap() => KindMap.Parse(Utf8($$$"""{"byProfile":{"{{{LabProfile}}}":"LabObservation"}}"""));

    private static string LabObservation(string patient) =>
        $$$"""{"resourceType":"Observation","meta":{"profile":["http://example.org/other","{{{LabProfile}}}"]},"subject":{"reference":"Patient/{{{patient}}}"}}""";

    private static CorpusRecord Record(long line, string json) => new(Source, line, Utf8(json));

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
}
