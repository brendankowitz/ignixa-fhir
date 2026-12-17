// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

public class CohortEngineTests
{
    private const ulong Seed = 42;

    private static readonly InMemoryResourceWriter TwoHundred = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, 200);

    [Fact]
    public void GivenPatientIndex_WhenPatientIdComputed_ThenEqualsEmittedPatientId() =>
        CohortEngine.PatientId(42, 3).ShouldBe(EmittedPatientId(42, 3));

    [Fact]
    public void GivenTwoHundredPatients_WhenGenerated_ThenEveryPatientKindEmitted() =>
        ResourceKinds.All.Where(kind => TwoHundred.Get(kind.Kind).Count > 0).Select(kind => kind.Kind)
            .ShouldBe(EngineRuns.PatientKinds);

    [Fact]
    public void GivenShippedDefaultModel_WhenTwoHundredPatientsRun_ThenEveryKindEmittedAtLeastOnce()
    {
        // Arrange
        CohortEngine engine = CohortEngine.Create(ModelLoader.LoadDefault(), new EngineOptions(Seed));
        var writer = new NullResourceWriter();

        // Act
        engine.GenerateReference(0, writer);
        for (long i = 0; i < 200; i++)
        {
            engine.GeneratePatient(i, writer);
        }

        // Assert
        ResourceKinds.All.Count.ShouldBe(30);
        ResourceKinds.All.Where(kind => writer.Resources(kind.Kind) == 0).Select(kind => kind.Name).ShouldBeEmpty();
    }

    [Fact]
    public void GivenTwoHundredPatients_WhenGenerated_ThenOnePatientResourceEach() =>
        TwoHundred.Get(ResourceKind.Patient).Count.ShouldBe(200);

    [Fact]
    public void GivenTwoHundredPatients_WhenGenerated_ThenIdsAreUniquePerResourceType() =>
        AllResources().GroupBy(r => (string)r["resourceType"]!).ShouldAllBe(
            group => group.Select(r => (string)r["id"]!).Distinct().Count() == group.Count());

    [Fact]
    public void GivenTwoHundredPatientsWithTheirFacilities_WhenReferencesResolved_ThenAllResolve()
    {
        // Arrange: facilities of 64 patients, so the run spans four facilities and their reference resources.
        InMemoryResourceWriter run = EngineRuns.GenerateRun(EngineRuns.Patched("""{"topology":{"patientsPerFacility":64}}"""), Seed, 0, 200);
        List<JsonObject> resources = [.. ResourceKinds.All.SelectMany(kind => EngineRuns.Parse(run, kind.Kind))];
        HashSet<string> emitted = [.. resources.Select(r => $"{r["resourceType"]}/{r["id"]}")];
        List<(string Path, string Reference)> references = [.. resources.SelectMany(r => ReferenceCensus.References(r, (string)r["resourceType"]!))];

        // Act
        List<(string Path, string Reference)> dangling = [.. references.Where(r => !emitted.Contains(r.Reference))];

        // Assert
        run.Get(ResourceKind.Organization).Count.ShouldBe(4);
        emitted.Count.ShouldBe(resources.Count);
        references.Select(r => r.Path).Distinct().Order(StringComparer.Ordinal).ShouldBe(
        [
            "Condition.encounter",
            "Condition.subject",
            "Encounter.identifier.assigner",
            "Encounter.location.location",
            "Encounter.partOf",
            "Encounter.serviceProvider",
            "Encounter.subject",
            "Location.managingOrganization",
            "Location.partOf",
            "Medication.ingredient.itemReference",
            "MedicationAdministration.context",
            "MedicationAdministration.request",
            "MedicationAdministration.subject",
            "MedicationDispense.authorizingPrescription",
            "MedicationDispense.context",
            "MedicationDispense.subject",
            "MedicationRequest.encounter",
            "MedicationRequest.medicationReference",
            "MedicationRequest.subject",
            "MedicationStatement.context",
            "MedicationStatement.subject",
            "Observation.derivedFrom",
            "Observation.encounter",
            "Observation.hasMember",
            "Observation.specimen",
            "Observation.subject",
            "Patient.managingOrganization",
            "Procedure.encounter",
            "Procedure.subject",
            "Specimen.subject",
        ]);
        dangling.ShouldBeEmpty();
    }

    [Fact]
    public void GivenLabObservations_WhenGenerated_ThenSpecimenIsSamePatientLabSpecimen()
    {
        // Arrange
        Dictionary<string, string> specimenPatient = EngineRuns.Parse(TwoHundred, ResourceKind.LabSpecimen)
            .ToDictionary(s => $"Specimen/{s["id"]}", s => (string)s["subject"]!["reference"]!);

        // Act
        var refs = EngineRuns.Parse(TwoHundred, ResourceKind.LabObservation).Select(o => new
        {
            SpecimenPatient = specimenPatient[(string)o["specimen"]!["reference"]!],
            ObservationPatient = (string)o["subject"]!["reference"]!,
        }).ToList();

        // Assert
        refs.ShouldNotBeEmpty();
        refs.ShouldAllBe(r => r.SpecimenPatient == r.ObservationPatient);
    }

    [Fact]
    public void GivenLabObservations_WhenGenerated_ThenEffectiveEqualsCollectionAndLiesInHospitalStay()
    {
        // Arrange
        Dictionary<string, JsonObject> specimens = EngineRuns.Parse(TwoHundred, ResourceKind.LabSpecimen).ToDictionary(s => $"Specimen/{s["id"]}");
        Dictionary<string, JsonObject> stays = EngineRuns.Parse(TwoHundred, ResourceKind.HospitalEncounter).ToDictionary(e => $"Encounter/{e["id"]}");

        // Act / Assert
        foreach (JsonObject observation in EngineRuns.Parse(TwoHundred, ResourceKind.LabObservation))
        {
            DateTimeOffset effective = Instant(observation["effectiveDateTime"]);
            effective.ShouldBe(Instant(specimens[(string)observation["specimen"]!["reference"]!]["collection"]!["collectedDateTime"]));
            JsonNode period = stays[(string)observation["encounter"]!["reference"]!]["period"]!;
            effective.ShouldBeInRange(Instant(period["start"]), Instant(period["end"]));
        }
    }

    [Fact]
    public void GivenChartObservations_WhenGenerated_ThenEachLiesInItsIcuStay()
    {
        // Arrange
        Dictionary<string, JsonObject> icuStays = EngineRuns.Parse(TwoHundred, ResourceKind.IcuEncounter).ToDictionary(e => $"Encounter/{e["id"]}");
        List<JsonObject> chart = [.. EngineRuns.Parse(TwoHundred, ResourceKind.IcuChartObservation)];

        // Act / Assert
        chart.ShouldNotBeEmpty();
        foreach (JsonObject observation in chart)
        {
            JsonNode period = icuStays[(string)observation["encounter"]!["reference"]!]["period"]!;
            Instant(observation["effectiveDateTime"]).ShouldBeInRange(Instant(period["start"]), Instant(period["end"]));
        }
    }

    [Fact]
    public void GivenChartCountsPerBin_WhenGenerated_ThenRoundsFollowIcuDurationBinNotHospitalStayBin()
    {
        // Arrange: one, two and three rounds for short (<2 d), medium (<7 d) and long ICU segments.
        InMemoryResourceWriter output = EngineRuns.Generate(
            EngineRuns.Patched("""
                {"volumes":{"chart":{"density":1,"counts":{
                  "short":{"family":"const","value":1,"knots":null},
                  "medium":{"family":"const","value":2,"knots":null},
                  "long":{"family":"const","value":3,"knots":null}}}}}
                """),
            Seed,
            0,
            200);
        int items = EngineRuns.GoldenModel.Model.Items.Chart.Count;
        Dictionary<string, int> chartPerIcuStay = EngineRuns.Parse(output, ResourceKind.IcuChartObservation)
            .Where(o => o.ContainsKey("valueQuantity"))
            .GroupBy(o => (string)o["encounter"]!["reference"]!)
            .ToDictionary(g => g.Key, g => g.Count());
        List<JsonObject> hospitalStays = [.. EngineRuns.Parse(output, ResourceKind.HospitalEncounter)];
        int icuBinDiffersFromStayBin = 0;

        // Act / Assert
        foreach (JsonObject icu in EngineRuns.Parse(output, ResourceKind.IcuEncounter))
        {
            int expectedRounds = Rounds(Days(icu));
            chartPerIcuStay[$"Encounter/{icu["id"]}"].ShouldBe(expectedRounds * items);
            JsonObject stay = hospitalStays.Single(h =>
                (string)h["subject"]!["reference"]! == (string)icu["subject"]!["reference"]!
                && Instant(h["period"]!["start"]) <= Instant(icu["period"]!["start"])
                && Instant(icu["period"]!["end"]) <= Instant(h["period"]!["end"]));
            if (Rounds(Days(stay)) != expectedRounds)
            {
                icuBinDiffersFromStayBin++;
            }
        }

        icuBinDiffersFromStayBin.ShouldBeGreaterThan(0, "the sample must contain ICU segments binned differently from their stay");

        static double Days(JsonObject encounter) =>
            (Instant(encounter["period"]!["end"]) - Instant(encounter["period"]!["start"])).TotalDays;

        static int Rounds(double days) => days < 2 ? 1 : days < 7 ? 2 : 3;
    }

    [Fact]
    public void GivenChartItems_WhenGenerated_ThenSpO2IsCodedByPulseOximetry() =>
        EngineRuns.Parse(TwoHundred, ResourceKind.IcuChartObservation).Select(o => (string)o["code"]!["coding"]![0]!["code"]!)
            .Distinct().ShouldContain("59408-5");

    [Fact]
    public void GivenDeceasedPatients_WhenGenerated_ThenDeathAfterBirthAndAtOrAfterLastDischarge()
    {
        // Arrange
        ILookup<string, JsonObject> staysByPatient = EngineRuns.Parse(TwoHundred, ResourceKind.HospitalEncounter)
            .ToLookup(e => (string)e["subject"]!["reference"]!);
        List<JsonObject> deceased = [.. EngineRuns.Parse(TwoHundred, ResourceKind.Patient).Where(p => p["deceasedDateTime"] is not null)];

        // Act / Assert
        deceased.ShouldNotBeEmpty();
        deceased.Count.ShouldBeLessThan(200);
        foreach (JsonObject patient in deceased)
        {
            DateTimeOffset death = Instant(patient["deceasedDateTime"]);
            death.ShouldBeGreaterThan(DateTimeOffset.Parse((string)patient["birthDate"]!, CultureInfo.InvariantCulture));
            DateTimeOffset lastDischarge = staysByPatient[$"Patient/{patient["id"]}"].Max(e => Instant(e["period"]!["end"]));
            death.ShouldBeGreaterThanOrEqualTo(lastDischarge);
        }
    }

    [Fact]
    public void GivenPatients_WhenGenerated_ThenOnlyUsCoreExtensionsAndValidGender()
    {
        // Arrange
        string[] genders = ["male", "female", "other", "unknown"];
        string[] usCore =
        [
            "http://hl7.org/fhir/us/core/StructureDefinition/us-core-race",
            "http://hl7.org/fhir/us/core/StructureDefinition/us-core-ethnicity",
            "http://hl7.org/fhir/us/core/StructureDefinition/us-core-birthsex",
        ];

        // Act / Assert
        foreach (JsonObject patient in EngineRuns.Parse(TwoHundred, ResourceKind.Patient))
        {
            genders.ShouldContain((string)patient["gender"]!);
            patient["extension"]!.AsArray().Select(extension => (string)extension!["url"]!).ShouldBeSubsetOf(usCore);
        }
    }

    [Fact]
    public void GivenEncounterKinds_WhenGenerated_ThenEachKindHasItsClassAndProfile()
    {
        // Act / Assert
        EncounterFacts(ResourceKind.HospitalEncounter).ShouldBe([("IMP", "http://ignixa.dev/fhir/cohort/StructureDefinition/hospital-encounter")]);
        EncounterFacts(ResourceKind.EdEncounter).ShouldBe([("EMER", "http://ignixa.dev/fhir/cohort/StructureDefinition/ed-encounter")]);
        EncounterFacts(ResourceKind.IcuEncounter).ShouldBe([("ACUTE", "http://ignixa.dev/fhir/cohort/StructureDefinition/icu-encounter")]);
    }

    [Fact]
    public void GivenTwentyPatients_WhenValidatedAgainstR4_ThenEveryPatientKindHasNoErrors()
    {
        // Arrange
        InMemoryResourceWriter sample = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, 20);

        // Act
        List<string> errors = [];
        foreach (ResourceKind kind in EngineRuns.PatientKinds)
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
    public void GivenPanelWeightZero_WhenGenerated_ThenPanelItemsNeverEmitted() =>
        EngineRuns.Generate(EngineRuns.Patched("""{"panels":{"lactate":{"weight":0}}}"""), Seed, 0, 50)
            .Get(ResourceKind.LabObservation).Select(o => (string)JsonNode.Parse(o)!["code"]!["coding"]![0]!["code"]!)
            .ShouldNotContain("2524-7");

    [Fact]
    public void GivenDensityZero_WhenGenerated_ThenGroupEmitsNothing()
    {
        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(
            EngineRuns.Patched("""{"volumes":{"lab":{"density":0},"chart":{"density":0}}}"""), Seed, 0, 50);

        // Assert
        output.Get(ResourceKind.LabSpecimen).ShouldBeEmpty();
        output.Get(ResourceKind.LabObservation).ShouldBeEmpty();
        output.Get(ResourceKind.IcuChartObservation).ShouldBeEmpty();
        output.Get(ResourceKind.IcuEncounter).ShouldNotBeEmpty();
    }

    [Fact]
    public void GivenModelMissingRequiredCanonical_WhenEngineCreated_ThenErrorAtCanonicalPath() =>
        Should.Throw<ModelValidationException>(() => CohortEngine.Create(
                EngineRuns.Patched("""{"canonicals":{"labObservationProfile":null,"patientProfile":null}}"""),
                new EngineOptions(Seed)))
            .Errors.Select(e => e.JsonPath).ShouldBe(["$.canonicals.labObservationProfile", "$.canonicals.patientProfile"]);

    [Fact]
    public void GivenShippedDefaultModel_WhenPatientGenerated_ThenPatientEmitted()
    {
        // Arrange
        var writer = new NullResourceWriter();

        // Act
        CohortEngine.Create(ModelLoader.LoadDefault(), new EngineOptions(Seed)).GeneratePatient(0, writer);

        // Assert
        writer.Resources(ResourceKind.Patient).ShouldBe(1);
    }

    [Fact]
    public void GivenNegativePatientIndex_WhenGenerated_ThenThrows() =>
        Should.Throw<ArgumentOutOfRangeException>(() =>
            CohortEngine.Create(EngineRuns.GoldenModel, new EngineOptions(Seed)).GeneratePatient(-1, new NullResourceWriter()));

    private static string EmittedPatientId(ulong seed, long patientIndex)
    {
        var writer = new InMemoryResourceWriter();
        CohortEngine.Create(EngineRuns.GoldenModel, new EngineOptions(seed)).GeneratePatient(patientIndex, writer);
        return (string)EngineRuns.Parse(writer, ResourceKind.Patient).Single()["id"]!;
    }

    private static IEnumerable<JsonObject> AllResources() =>
        EngineRuns.PatientKinds.SelectMany(kind => EngineRuns.Parse(TwoHundred, kind));

    private static List<(string ClassCode, string Profile)> EncounterFacts(ResourceKind kind) =>
        [.. EngineRuns.Parse(TwoHundred, kind)
            .Select(e => ((string)e["class"]!["code"]!, (string)e["meta"]!["profile"]![0]!))
            .Distinct()];

    private static DateTimeOffset Instant(JsonNode? node) =>
        DateTimeOffset.Parse((string)node!, CultureInfo.InvariantCulture);
}
