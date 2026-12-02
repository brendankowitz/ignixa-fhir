// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Providers;

public class DiagnosesProviderTests
{
    private const ulong Seed = 42;
    private const int Patients = 200;
    private const int IndependencePatients = 40;

    // Labs and charting off: they are independent of diagnoses and would only cost memory in the large runs.
    private const string NoLabsOrCharting = """{"volumes":{"lab":{"density":0},"chart":{"density":0}}}""";

    private const string DiagnosisPatch =
        """{"items":{"diagnosis":{"I10":{"weight":40}},"procedure":{"5A1955Z":{"weight":9}}},"volumes":{"diagnosis":{"density":2},"procedureEvent":{"density":2}}}""";

    private static readonly InMemoryResourceWriter Sample = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, Patients);

    private static readonly Lazy<InMemoryResourceWriter> TwoThousand =
        new(() => EngineRuns.Generate(EngineRuns.Patched(NoLabsOrCharting), Seed, 0, 2_000));

    private static readonly Lazy<InMemoryResourceWriter> IndependenceBase =
        new(() => EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, IndependencePatients));

    [Theory]
    [InlineData(ResourceKind.HospitalCondition, "diagnosis")]
    [InlineData(ResourceKind.HospitalProcedure, "procedure")]
    public void GivenTwoThousandPatients_WhenGenerated_ThenCountsPerStayFollowVolumesByLosBin(ResourceKind kind, string group)
    {
        // Arrange
        CohortModel model = EngineRuns.GoldenModel.Model;
        VolumeGroup volume = group == "diagnosis" ? model.Volumes.Diagnosis! : model.Volumes.Procedure!;
        var binner = new LosBinner(model.Topology.LosBins);
        Dictionary<string, int> perEncounter = EngineRuns.Parse(TwoThousand.Value, kind)
            .GroupBy(r => (string)r["encounter"]!["reference"]!)
            .ToDictionary(g => g.Key, g => g.Count());

        // Act
        Dictionary<string, double> observed = EngineRuns.Parse(TwoThousand.Value, ResourceKind.HospitalEncounter)
            .GroupBy(e => binner.Bin(Days(e)))
            .ToDictionary(g => g.Key, g => g.Average(e => perEncounter.GetValueOrDefault($"Encounter/{e["id"]}")));

        // Assert
        observed.Keys.ShouldBe(model.Topology.LosBins.Keys, ignoreOrder: true);
        foreach ((string bin, double mean) in observed)
        {
            double expected = ExpectedCount(volume, bin);
            mean.ShouldBe(expected, expected * 0.05, $"{kind} mean per stay in bin {bin}");
        }
    }

    [Theory]
    [InlineData(ResourceKind.HospitalCondition, ResourceKind.HospitalEncounter)]
    [InlineData(ResourceKind.EdCondition, ResourceKind.EdEncounter)]
    [InlineData(ResourceKind.HospitalProcedure, ResourceKind.HospitalEncounter)]
    [InlineData(ResourceKind.EdProcedure, ResourceKind.EdEncounter)]
    [InlineData(ResourceKind.IcuProcedure, ResourceKind.IcuEncounter)]
    public void GivenKind_WhenGenerated_ThenEncounterIsSamePatientEncounterOfMatchingClass(ResourceKind kind, ResourceKind encounterKind)
    {
        // Arrange
        Dictionary<string, JsonObject> encounters = EncountersById(encounterKind);
        List<JsonObject> resources = [.. EngineRuns.Parse(Sample, kind)];

        // Act / Assert
        resources.ShouldNotBeEmpty();
        foreach (JsonObject resource in resources)
        {
            JsonObject encounter = encounters[(string)resource["encounter"]!["reference"]!];
            ((string)encounter["subject"]!["reference"]!).ShouldBe((string)resource["subject"]!["reference"]!);
        }
    }

    [Fact]
    public void GivenProcedureCodesWithCategoryAndBodySite_WhenGenerated_ThenTheirProceduresCarryThemAndNothingElseMoves()
    {
        // Arrange
        EffectiveModel patched = EngineRuns.Patched("""
            {"items":{"icuProcedure":{
                "112798008":{"category":"387713003","categoryDisplay":"Surgical procedure","bodySite":"44567001","bodySiteDisplay":"Tracheal structure"},
                "1258985005":{"category":"277132007","categoryDisplay":"Therapeutic procedure"}}}}
            """);

        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(patched, Seed, 0, Patients);
        List<JsonObject> procedures = [.. EngineRuns.Parse(output, ResourceKind.IcuProcedure)];

        // Assert
        procedures.Select(Code).ShouldContain("112798008");
        procedures.Select(Code).ShouldContain("1258985005");
        foreach (JsonObject procedure in procedures)
        {
            (string? Category, string? BodySite) expected = Code(procedure) switch
            {
                "112798008" => ("387713003|Surgical procedure", "44567001|Tracheal structure"),
                "1258985005" => ("277132007|Therapeutic procedure", null),
                _ => (null, null),
            };
            Coding(procedure["category"]).ShouldBe(expected.Category);
            Coding(procedure["bodySite"]?.AsArray().ShouldHaveSingleItem()).ShouldBe(expected.BodySite);
        }

        List<string> unchanged = [.. Sample.Get(ResourceKind.IcuProcedure).Select(Encoding.UTF8.GetString).Where(line => !line.Contains("112798008", StringComparison.Ordinal) && !line.Contains("1258985005", StringComparison.Ordinal))];
        unchanged.ShouldNotBeEmpty();
        unchanged.ShouldBeSubsetOf(output.Get(ResourceKind.IcuProcedure).Select(Encoding.UTF8.GetString));

        static string Code(JsonObject procedure) => (string)procedure["code"]!["coding"]![0]!["code"]!;

        static string? Coding(JsonNode? concept) => concept is null
            ? null
            : concept["coding"]!.AsArray().ShouldHaveSingleItem() is { } coding && (string)coding["system"]! == "http://snomed.info/sct"
                ? $"{coding["code"]}|{coding["display"]}"
                : "not SNOMED CT";
    }

    [Fact]
    public void GivenIcuProcedures_WhenGenerated_ThenPerformedPeriodLiesWithinIcuStay()
    {
        // Arrange
        Dictionary<string, JsonObject> icuStays = EncountersById(ResourceKind.IcuEncounter);
        List<JsonObject> procedures = [.. EngineRuns.Parse(Sample, ResourceKind.IcuProcedure)];

        // Act / Assert
        procedures.ShouldNotBeEmpty();
        foreach (JsonObject procedure in procedures)
        {
            procedure["performedDateTime"].ShouldBeNull();
            JsonNode stay = icuStays[(string)procedure["encounter"]!["reference"]!]["period"]!;
            DateTimeOffset start = Instant(procedure["performedPeriod"]!["start"]);
            DateTimeOffset end = Instant(procedure["performedPeriod"]!["end"]);
            start.ShouldBeInRange(Instant(stay["start"]), end);
            end.ShouldBeLessThanOrEqualTo(Instant(stay["end"]));
        }
    }

    [Fact]
    public void GivenEdProcedures_WhenGenerated_ThenPerformedDateTimeLiesWithinTheEdVisitAsWritten() =>
        AssertPerformedWithinEncounter(Sample, ResourceKind.EdProcedure, ResourceKind.EdEncounter);

    [Fact]
    public void GivenMidnightProcedureTimesOff_WhenGenerated_ThenHospitalProcedurePerformedDateTimeLiesWithinEncounter() =>
        AssertPerformedWithinEncounter(
            EngineRuns.Generate(EngineRuns.Patched("""{"quirks":{"midnightProcedureTimes":false}}"""), Seed, 0, IndependencePatients),
            ResourceKind.HospitalProcedure,
            ResourceKind.HospitalEncounter);

    [Fact]
    public void GivenMidnightProcedureTimes_WhenGenerated_ThenHospitalProcedureIsPerformedOnALocalDayOfTheStay()
    {
        // Arrange
        Dictionary<string, JsonObject> encounters = EncountersById(ResourceKind.HospitalEncounter);

        // Act / Assert: padded to midnight, the instant may precede admission, but never the admission's day.
        foreach (JsonObject procedure in EngineRuns.Parse(Sample, ResourceKind.HospitalProcedure))
        {
            JsonNode period = encounters[(string)procedure["encounter"]!["reference"]!]["period"]!;
            string day = ((string)procedure["performedDateTime"]!)[..10];
            string.CompareOrdinal(day, ((string)period["start"]!)[..10]).ShouldBeGreaterThanOrEqualTo(0);
            string.CompareOrdinal(day, ((string)period["end"]!)[..10]).ShouldBeLessThanOrEqualTo(0);
        }
    }

    [Theory]
    [InlineData(ResourceKind.HospitalCondition)]
    [InlineData(ResourceKind.EdCondition)]
    [InlineData(ResourceKind.HospitalProcedure)]
    [InlineData(ResourceKind.EdProcedure)]
    [InlineData(ResourceKind.IcuProcedure)]
    public void GivenKind_WhenGenerated_ThenIdentifierIsEncounterIdentifierWithOneBasedSequence(ResourceKind kind)
    {
        // Arrange
        Dictionary<string, string> encounterIdentifiers = EngineRuns.EncounterKinds.SelectMany(k => EngineRuns.Parse(Sample, k))
            .ToDictionary(e => $"Encounter/{e["id"]}", e => (string)e["identifier"]![0]!["value"]!);
        ILookup<string, JsonObject> byEncounter = EngineRuns.Parse(Sample, kind).ToLookup(r => (string)r["encounter"]!["reference"]!);

        // Act / Assert
        byEncounter.ShouldNotBeEmpty();
        foreach (IGrouping<string, JsonObject> encounter in byEncounter)
        {
            string encounterIdentifier = encounterIdentifiers[encounter.Key];
            encounter.Select(r => (string)r["identifier"]![0]!["value"]!)
                .ShouldBe([.. Enumerable.Range(1, encounter.Count()).Select(n => string.Create(CultureInfo.InvariantCulture, $"{encounterIdentifier}-{n}"))]);
        }
    }

    [Theory]
    [InlineData(ResourceKind.HospitalCondition)]
    [InlineData(ResourceKind.EdCondition)]
    public void GivenConditions_WhenGenerated_ThenCodesAreDistinctPerEncounter(ResourceKind kind) =>
        EngineRuns.Parse(Sample, kind).GroupBy(r => (string)r["encounter"]!["reference"]!)
            .ShouldAllBe(g => g.Select(r => (string)r["code"]!["coding"]![0]!["code"]!).Distinct().Count() == g.Count());

    [Theory]
    [InlineData(ResourceKind.HospitalCondition, "http://hl7.org/fhir/sid/icd-10-cm", "diagnosis")]
    [InlineData(ResourceKind.EdCondition, "http://hl7.org/fhir/sid/icd-10-cm", "diagnosis")]
    [InlineData(ResourceKind.HospitalProcedure, "http://www.cms.gov/Medicare/Coding/ICD10", "procedure")]
    [InlineData(ResourceKind.EdProcedure, "http://snomed.info/sct", "edProcedure")]
    [InlineData(ResourceKind.IcuProcedure, "http://snomed.info/sct", "icuProcedure")]
    public void GivenKind_WhenGenerated_ThenCodedFromItsCatalog(ResourceKind kind, string system, string catalog)
    {
        // Arrange
        ItemsSection items = EngineRuns.GoldenModel.Model.Items;
        IReadOnlyDictionary<string, CodedItemSpec> codes = catalog switch
        {
            "diagnosis" => items.Diagnosis,
            "procedure" => items.Procedure,
            "edProcedure" => items.EdProcedure,
            _ => items.IcuProcedure,
        };

        // Act
        List<JsonNode> codings = [.. EngineRuns.Parse(Sample, kind).Select(r => r["code"]!["coding"]![0]!)];

        // Assert
        codings.ShouldNotBeEmpty();
        codings.ShouldAllBe(c => (string)c["system"]! == system && codes[(string)c["code"]!].Display == (string)c["display"]!);
    }

    [Fact]
    public void GivenConditions_WhenGenerated_ThenEncounterDiagnosisCategory() =>
        EngineRuns.Parse(Sample, ResourceKind.HospitalCondition).Concat(EngineRuns.Parse(Sample, ResourceKind.EdCondition)).ShouldAllBe(c =>
            (string)c["category"]![0]!["coding"]![0]!["system"]! == "http://terminology.hl7.org/CodeSystem/condition-category"
            && (string)c["category"]![0]!["coding"]![0]!["code"]! == "encounter-diagnosis");

    [Fact]
    public void GivenCodeWeightZero_WhenGenerated_ThenCodeNeverEmitted()
    {
        // Arrange: the code is common at its golden weight, so its absence is not luck.
        Sample.Get(ResourceKind.HospitalCondition).Select(Code).ShouldContain("I10");

        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(EngineRuns.Patched("""{"items":{"diagnosis":{"I10":{"weight":0}}}}"""), Seed, 0, Patients);

        // Assert
        output.Get(ResourceKind.HospitalCondition).Concat(output.Get(ResourceKind.EdCondition)).Select(Code).ShouldNotContain("I10");

        static string Code(byte[] condition) => (string)JsonNode.Parse(condition)!["code"]!["coding"]![0]!["code"]!;
    }

    [Fact]
    public void GivenCountAboveCatalog_WhenGenerated_ThenEachStayHasEveryPositivelyWeightedCodeOnce()
    {
        // Arrange
        int positive = EngineRuns.GoldenModel.Model.Items.Diagnosis.Count(item => item.Value.Weight > 0);
        EffectiveModel model = EngineRuns.Patched("""
            {"volumes":{"diagnosis":{"density":1,"counts":{
              "short":{"family":"const","value":100,"knots":null},
              "medium":{"family":"const","value":100,"knots":null},
              "long":{"family":"const","value":100,"knots":null}}}}}
            """);

        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(model, Seed, 0, 20);

        // Assert
        List<IGrouping<string, JsonObject>> stays = [.. EngineRuns.Parse(output, ResourceKind.HospitalCondition).GroupBy(r => (string)r["encounter"]!["reference"]!)];
        stays.Count.ShouldBe(output.Get(ResourceKind.HospitalEncounter).Count);
        stays.ShouldAllBe(g => g.Count() == positive && g.Select(r => (string)r["code"]!["coding"]![0]!["code"]!).Distinct().Count() == positive);
    }

    [Theory]
    [InlineData(ResourceKind.Patient)]
    [InlineData(ResourceKind.HospitalEncounter)]
    [InlineData(ResourceKind.EdEncounter)]
    [InlineData(ResourceKind.IcuEncounter)]
    [InlineData(ResourceKind.LabSpecimen)]
    [InlineData(ResourceKind.LabObservation)]
    [InlineData(ResourceKind.IcuChartObservation)]
    public void GivenDiagnosisModelChange_WhenGenerated_ThenChartAndLabBytesUnchanged(ResourceKind kind)
    {
        // Arrange: an empty kind would make the comparison vacuous.
        IndependenceBase.Value.Get(kind).ShouldNotBeEmpty();

        // Act / Assert
        EngineRuns.Generate(EngineRuns.Patched(DiagnosisPatch), Seed, 0, IndependencePatients).ToNdjson(kind)
            .ShouldBe(IndependenceBase.Value.ToNdjson(kind));
    }

    [Theory]
    [InlineData(ResourceKind.HospitalCondition)]
    [InlineData(ResourceKind.HospitalProcedure)]
    [InlineData(ResourceKind.IcuProcedure)]
    public void GivenDiagnosisModelChange_WhenGenerated_ThenPatchedKindBytesChange(ResourceKind kind) =>
        EngineRuns.Generate(EngineRuns.Patched(DiagnosisPatch), Seed, 0, IndependencePatients).ToNdjson(kind)
            .ShouldNotBe(IndependenceBase.Value.ToNdjson(kind));

    [Theory]
    [InlineData(ResourceKind.HospitalCondition)]
    [InlineData(ResourceKind.EdCondition)]
    [InlineData(ResourceKind.EdProcedure)]
    public void GivenProcedureCatalogChange_WhenGenerated_ThenOtherDiagnosisKindBytesUnchanged(ResourceKind kind) =>
        EngineRuns.Generate(EngineRuns.Patched("""{"items":{"procedure":{"5A1955Z":{"weight":9}}},"volumes":{"procedure":{"density":2}}}"""), Seed, 0, IndependencePatients)
            .ToNdjson(kind).ShouldBe(IndependenceBase.Value.ToNdjson(kind));

    [Fact]
    public void GivenDiagnosisDensityHalved_WhenGenerated_ThenRetainedConditionsKeepTheirBytes()
    {
        // Arrange
        double halved = EngineRuns.GoldenModel.Model.Volumes.Diagnosis!.Density / 2;
        EffectiveModel thinned = EngineRuns.Patched("""{"volumes":{"diagnosis":{"density":""" + halved.ToString(CultureInfo.InvariantCulture) + "}}}");

        // Act
        IReadOnlyList<byte[]> thinnedConditions = EngineRuns.Generate(thinned, Seed, 0, IndependencePatients).Get(ResourceKind.HospitalCondition);

        // Assert
        IReadOnlyList<byte[]> baseConditions = IndependenceBase.Value.Get(ResourceKind.HospitalCondition);
        thinnedConditions.Count.ShouldBeGreaterThan(0);
        thinnedConditions.Count.ShouldBeLessThan(baseConditions.Count);
        HashSet<string> baseLines = [.. baseConditions.Select(Convert.ToBase64String)];
        thinnedConditions.ShouldAllBe(line => baseLines.Contains(Convert.ToBase64String(line)));
    }

    [Fact]
    public void GivenTwentyPatients_WhenValidatedAgainstR4_ThenEveryDiagnosisKindHasNoErrors()
    {
        // Arrange
        InMemoryResourceWriter sample = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, 20);

        // Act
        List<string> errors = [];
        foreach (ResourceKind kind in EngineRuns.DiagnosisKinds)
        {
            IReadOnlyList<byte[]> resources = sample.Get(kind);
            resources.ShouldNotBeEmpty($"{kind} should be sampled");
            foreach (byte[] resource in resources)
            {
                errors.AddRange(R4Validator.Errors(resource));
            }
        }

        // Assert
        errors.ShouldBeEmpty();
    }

    [Fact]
    public void GivenDiagnosisVolumesAbsent_WhenGenerated_ThenNoDiagnosisKindsAndOthersUnchanged()
    {
        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(
            EngineRuns.Patched("""{"volumes":{"diagnosis":null,"edDiagnosis":null,"procedure":null,"edProcedure":null,"procedureEvent":null}}"""),
            Seed,
            0,
            IndependencePatients);

        // Assert
        EngineRuns.DiagnosisKinds.ShouldAllBe(kind => output.Get(kind).Count == 0);
        output.ToNdjson(ResourceKind.LabObservation).ShouldBe(IndependenceBase.Value.ToNdjson(ResourceKind.LabObservation));
    }

    // E[round(count * density)] for a stay in the bin, by the midpoint rule over the uniform draw.
    private static double ExpectedCount(VolumeGroup volume, string bin)
    {
        const int Steps = 100_000;
        IDistribution counts = DistributionFactory.Create(volume.Counts[bin], "$.counts");
        double total = 0;
        for (int i = 0; i < Steps; i++)
        {
            total += Math.Round(counts.Sample((i + 0.5) / Steps) * volume.Density, MidpointRounding.AwayFromZero);
        }

        return total / Steps;
    }

    private static Dictionary<string, JsonObject> EncountersById(ResourceKind kind) =>
        EngineRuns.Parse(Sample, kind).ToDictionary(e => $"Encounter/{e["id"]}");

    private static void AssertPerformedWithinEncounter(InMemoryResourceWriter run, ResourceKind kind, ResourceKind encounterKind)
    {
        Dictionary<string, JsonObject> encounters = EngineRuns.Parse(run, encounterKind).ToDictionary(e => $"Encounter/{e["id"]}");
        List<JsonObject> procedures = [.. EngineRuns.Parse(run, kind)];
        procedures.ShouldNotBeEmpty();
        foreach (JsonObject procedure in procedures)
        {
            procedure["performedPeriod"].ShouldBeNull();
            JsonNode period = encounters[(string)procedure["encounter"]!["reference"]!]["period"]!;
            Instant(procedure["performedDateTime"]).ShouldBeInRange(Instant(period["start"]), Instant(period["end"]));
        }
    }

    private static double Days(JsonObject encounter) =>
        (Instant(encounter["period"]!["end"]) - Instant(encounter["period"]!["start"])).TotalDays;

    private static DateTimeOffset Instant(JsonNode? node) =>
        DateTimeOffset.Parse((string)node!, CultureInfo.InvariantCulture);
}
