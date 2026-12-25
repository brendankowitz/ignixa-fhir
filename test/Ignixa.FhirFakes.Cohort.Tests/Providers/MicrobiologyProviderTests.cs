// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Providers;

public class MicrobiologyProviderTests
{
    private const ulong Seed = 42;
    private const int Patients = 200;
    private const int IndependencePatients = 40;
    private const string Loinc = "http://loinc.org";
    private const string Snomed = "http://snomed.info/sct";
    private const string SpecimenTypeSystem = "http://terminology.hl7.org/CodeSystem/v2-0487";
    private const string InterpretationSystem = "http://terminology.hl7.org/CodeSystem/v3-ObservationInterpretation";

    // Only microbiology: every other group is independent of it and would only cost time and memory.
    private const string MicrobiologyOnly = """
        {"volumes":{"lab":null,"chart":null,"diagnosis":null,"edDiagnosis":null,"procedure":null,"edProcedure":null,
          "procedureEvent":null,"medication":null,"edMedication":null,"edMedicationStatement":null,"icuMedication":null,
          "output":null,"datetimeEvent":null,"edTriage":null,"edVitalSigns":null}}
        """;

    private const string MicrobiologyPatch = """
        {"items":{"organism":{"112283007":{"weight":9}},"antibiotic":{"18864-9":{"resistant":0.9}}},
         "volumes":{"microbiology":{"density":2}},"chains":{"testToOrganism":{"share":0.9}}}
        """;

    private static readonly Dictionary<string, string> Interpretations = new(StringComparer.Ordinal)
    {
        ["S"] = "Susceptible",
        ["I"] = "Intermediate",
        ["R"] = "Resistant",
    };

    private static readonly InMemoryResourceWriter Sample = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, Patients);

    private static readonly Lazy<EffectiveModel> DefaultMicrobiologyModel = new(() => ModelLoader.Load(
    [
        new ModelLayer("default", ModelLoader.LoadDefault().Merged),
        new ModelLayer("microbiology-only", (JsonObject)JsonNode.Parse(MicrobiologyOnly)!),
    ]));

    private static readonly Lazy<InMemoryResourceWriter> DefaultTenThousand =
        new(() => EngineRuns.Generate(DefaultMicrobiologyModel.Value, Seed, 0, 10_000));

    private static readonly Lazy<InMemoryResourceWriter> IndependenceBase =
        new(() => EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, IndependencePatients));

    public static TheoryData<ResourceKind> OtherProviderKinds() => [.. EngineRuns.PatientKinds.Except(EngineRuns.MicrobiologyKinds)];

    [Fact]
    public void GivenDefaultModel_WhenTenThousandPatientsGenerated_ThenShareOfOrganismsWithoutSusceptibilityIsHeadline()
    {
        // Arrange
        List<JsonObject> organisms = [.. EngineRuns.Parse(DefaultTenThousand.Value, ResourceKind.MicrobiologyOrganismObservation)];
        HashSet<string> tested = [.. EngineRuns.Parse(DefaultTenThousand.Value, ResourceKind.MicrobiologySusceptibilityObservation).Select(DerivedFrom)];

        // Act
        double withoutSusceptibility = organisms.Count(o => !tested.Contains($"Observation/{o["id"]}")) / (double)organisms.Count;

        // Assert
        organisms.Count.ShouldBeGreaterThan(1_000);
        withoutSusceptibility.ShouldBe(0.65, 0.03);
    }

    [Fact]
    public void GivenDefaultModel_WhenTenThousandPatientsGenerated_ThenShareOfCulturesGrowingAnOrganismFollowsEachTestsPositivity()
    {
        // Arrange
        CohortModel model = DefaultMicrobiologyModel.Value.Model;
        HashSet<string> grew = [.. EngineRuns.Parse(DefaultTenThousand.Value, ResourceKind.MicrobiologyOrganismObservation).Select(DerivedFrom)];

        // Act
        var byTest = EngineRuns.Parse(DefaultTenThousand.Value, ResourceKind.MicrobiologyTestObservation)
            .GroupBy(t => (string)t["code"]!["coding"]![0]!["code"]!)
            .Select(g => new { Test = g.Key, Cultures = g.Count(), Positive = g.Count(t => grew.Contains($"Observation/{t["id"]}")) / (double)g.Count() })
            .ToList();

        // Assert: within four standard errors of each test's positivity, for tests with enough cultures to tell.
        byTest.Sum(t => t.Cultures).ShouldBeGreaterThan(5_000);
        var measured = byTest.Where(t => t.Cultures >= 500).ToList();
        measured.Count.ShouldBeGreaterThanOrEqualTo(2);
        foreach (var test in measured)
        {
            double expected = model.Items.MicroTest[test.Test].Positivity ?? model.Chains["testToOrganism"].Share;
            test.Positive.ShouldBe(expected, 4 * Math.Sqrt(expected * (1 - expected) / test.Cultures), test.Test);
        }
    }

    [Fact]
    public void GivenTestPositivityOverrides_WhenGenerated_ThenThoseTestsIgnoreTheChainShareAndOthersKeepIt()
    {
        // Arrange: blood cultures never grow, urine cultures always do; the golden model's chain share is 0.5.
        EffectiveModel patched = EngineRuns.Patched("""{"items":{"microTest":{"600-7":{"positivity":0},"630-4":{"positivity":1}}}}""");
        InMemoryResourceWriter output = EngineRuns.Generate(patched, Seed, 0, IndependencePatients);
        HashSet<string> grew = [.. EngineRuns.Parse(output, ResourceKind.MicrobiologyOrganismObservation).Select(DerivedFrom)];

        // Act
        ILookup<string, bool> positiveByTest = EngineRuns.Parse(output, ResourceKind.MicrobiologyTestObservation)
            .ToLookup(t => (string)t["code"]!["coding"]![0]!["code"]!, t => grew.Contains($"Observation/{t["id"]}"));

        // Assert
        positiveByTest["600-7"].ShouldNotBeEmpty();
        positiveByTest["600-7"].ShouldAllBe(positive => !positive);
        positiveByTest["630-4"].ShouldNotBeEmpty();
        positiveByTest["630-4"].ShouldAllBe(positive => positive);
    }

    [Fact]
    public void GivenTestPositivityChanged_WhenGenerated_ThenSpecimensUnchanged()
    {
        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(
            EngineRuns.Patched("""{"items":{"microTest":{"600-7":{"positivity":0.9}}}}"""), Seed, 0, IndependencePatients);

        // Assert
        output.ToNdjson(ResourceKind.MicrobiologySpecimen).ShouldBe(IndependenceBase.Value.ToNdjson(ResourceKind.MicrobiologySpecimen));
        output.ToNdjson(ResourceKind.MicrobiologyOrganismObservation).ShouldNotBe(IndependenceBase.Value.ToNdjson(ResourceKind.MicrobiologyOrganismObservation));
    }

    [Theory]
    [InlineData(ResourceKind.MicrobiologyOrganismObservation, "testToOrganism")]
    [InlineData(ResourceKind.MicrobiologySusceptibilityObservation, "organismToSusceptibility")]
    public void GivenChainedParents_WhenTenThousandPatientsGenerated_ThenChildrenPerChainedParentFollowChildren(ResourceKind kind, string chain)
    {
        // Arrange
        CohortModel model = DefaultMicrobiologyModel.Value.Model;
        int distinctCodes = kind == ResourceKind.MicrobiologyOrganismObservation
            ? model.Items.Organism.Values.Count(o => o.Weight > 0)
            : model.Items.Antibiotic.Values.Count(a => a.Weight > 0);

        // Act
        double mean = EngineRuns.Parse(DefaultTenThousand.Value, kind).GroupBy(DerivedFrom).Average(g => g.Count());

        // Assert: a parent never repeats a code, so its children are capped at the positively weighted codes.
        double expected = ExpectedRounded(model.Chains[chain].Children, density: 1, cap: distinctCodes);
        mean.ShouldBe(expected, expected * 0.05);
    }

    [Fact]
    public void GivenDefaultModel_WhenTenThousandPatientsGenerated_ThenSpecimensPerStayFollowVolumesByLosBin()
    {
        // Arrange
        CohortModel model = DefaultMicrobiologyModel.Value.Model;
        VolumeGroup volume = model.Volumes.Microbiology!;
        var binner = new LosBinner(model.Topology.LosBins);
        Dictionary<string, int> perEncounter = EngineRuns.Parse(DefaultTenThousand.Value, ResourceKind.MicrobiologyTestObservation)
            .GroupBy(t => Reference(t, "encounter"))
            .ToDictionary(g => g.Key, g => g.Count());

        // Act
        Dictionary<string, double> observed = EngineRuns.Parse(DefaultTenThousand.Value, ResourceKind.HospitalEncounter)
            .GroupBy(e => binner.Bin(Days(e)))
            .ToDictionary(g => g.Key, g => g.Average(e => perEncounter.GetValueOrDefault($"Encounter/{e["id"]}")));

        // Assert
        EngineRuns.Parse(DefaultTenThousand.Value, ResourceKind.MicrobiologySpecimen).Count()
            .ShouldBe(DefaultTenThousand.Value.Get(ResourceKind.MicrobiologyTestObservation).Count, "one culture per specimen");
        observed.Keys.ShouldBe(model.Topology.LosBins.Keys, ignoreOrder: true);
        foreach ((string bin, double mean) in observed)
        {
            double expected = ExpectedRounded(volume.Counts[bin], volume.Density, cap: int.MaxValue);
            mean.ShouldBe(expected, expected * 0.05, $"specimens per stay in bin {bin}");
        }
    }

    [Fact]
    public void GivenPatientsGeneratedAlone_WhenMicrobiologyReferencesResolved_ThenEveryReferenceIsTheSamePatientsResourceOfTheRightKind()
    {
        // Arrange
        CohortEngine engine = CohortEngine.Create(EngineRuns.GoldenModel, new EngineOptions(Seed));
        int checkedSusceptibilities = 0;

        for (int patient = 0; patient < 50; patient++)
        {
            var writer = new InMemoryResourceWriter();
            engine.GeneratePatient(patient, writer);
            string patientRef = $"Patient/{EngineRuns.Parse(writer, ResourceKind.Patient).Single()["id"]}";
            HashSet<string> stays = Ids(writer, ResourceKind.HospitalEncounter, "Encounter");
            Dictionary<string, JsonObject> specimens = ById(writer, ResourceKind.MicrobiologySpecimen, "Specimen");
            Dictionary<string, JsonObject> tests = ById(writer, ResourceKind.MicrobiologyTestObservation, "Observation");
            Dictionary<string, JsonObject> organisms = ById(writer, ResourceKind.MicrobiologyOrganismObservation, "Observation");

            // Act / Assert
            specimens.Values.ShouldAllBe(s => Reference(s, "subject") == patientRef);
            foreach (JsonObject observation in tests.Values.Concat(organisms.Values).Concat(EngineRuns.Parse(writer, ResourceKind.MicrobiologySusceptibilityObservation)))
            {
                Reference(observation, "subject").ShouldBe(patientRef);
                stays.ShouldContain(Reference(observation, "encounter"));
                specimens.ShouldContainKey(Reference(observation, "specimen"));
            }

            tests.Values.ShouldAllBe(t => t["derivedFrom"] == null);
            foreach (JsonObject organism in organisms.Values)
            {
                JsonObject test = tests[DerivedFrom(organism)];
                Reference(organism, "specimen").ShouldBe(Reference(test, "specimen"));
                Reference(organism, "encounter").ShouldBe(Reference(test, "encounter"));
            }

            foreach (JsonObject susceptibility in EngineRuns.Parse(writer, ResourceKind.MicrobiologySusceptibilityObservation))
            {
                JsonObject organism = organisms[DerivedFrom(susceptibility)];
                Reference(susceptibility, "specimen").ShouldBe(Reference(organism, "specimen"));
                Reference(susceptibility, "encounter").ShouldBe(Reference(organism, "encounter"));
                checkedSusceptibilities++;
            }
        }

        checkedSusceptibilities.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenMicrobiology_WhenGenerated_ThenEveryKindIsCodedFromItsCatalog()
    {
        // Arrange
        ItemsSection items = EngineRuns.GoldenModel.Model.Items;
        Dictionary<string, JsonObject> specimens = ById(Sample, ResourceKind.MicrobiologySpecimen, "Specimen");

        // Act / Assert
        foreach (JsonObject test in EngineRuns.Parse(Sample, ResourceKind.MicrobiologyTestObservation))
        {
            JsonNode code = AssertLaboratoryObservation(test);
            MicroTestSpec spec = items.MicroTest[(string)code["code"]!];
            ((string)code["display"]!).ShouldBe(spec.Display);
            JsonNode type = specimens[Reference(test, "specimen")]["type"]!["coding"]![0]!;
            ((string)type["system"]!).ShouldBe(SpecimenTypeSystem);
            ((string)type["code"]!).ShouldBe(spec.SpecimenType);
            ((string)type["display"]!).ShouldBe(spec.SpecimenDisplay);
        }

        foreach (JsonObject organism in EngineRuns.Parse(Sample, ResourceKind.MicrobiologyOrganismObservation))
        {
            JsonNode code = AssertLaboratoryObservation(organism);
            ((string)code["code"]!).ShouldBe("11475-1");
            JsonNode value = organism["valueCodeableConcept"]!["coding"]![0]!;
            ((string)value["system"]!).ShouldBe(Snomed);
            ((string)value["display"]!).ShouldBe(items.Organism[(string)value["code"]!].Display);
        }

        List<JsonObject> susceptibilities = [.. EngineRuns.Parse(Sample, ResourceKind.MicrobiologySusceptibilityObservation)];
        susceptibilities.ShouldNotBeEmpty();
        foreach (JsonObject susceptibility in susceptibilities)
        {
            JsonNode code = AssertLaboratoryObservation(susceptibility);
            ((string)code["display"]!).ShouldBe(items.Antibiotic[(string)code["code"]!].Display);
            susceptibility["valueCodeableConcept"].ShouldBeNull();
            JsonNode interpretation = susceptibility["interpretation"]!.AsArray().ShouldHaveSingleItem()!["coding"]![0]!;
            ((string)interpretation["system"]!).ShouldBe(InterpretationSystem);
            ((string)interpretation["display"]!).ShouldBe(Interpretations[(string)interpretation["code"]!]);
        }

        susceptibilities.Select(s => (string)s["interpretation"]![0]!["coding"]![0]!["code"]!).Distinct()
            .ShouldBe(["R", "S"], ignoreOrder: true, "the golden antibiotics have no intermediate share");
    }

    [Fact]
    public void GivenCultures_WhenGenerated_ThenPositiveExactlyWhenAnOrganismGrewAndOrganismsAndAntibioticsNeverRepeat()
    {
        // Arrange
        ILookup<string, JsonObject> organismsByTest = EngineRuns.Parse(Sample, ResourceKind.MicrobiologyOrganismObservation).ToLookup(DerivedFrom);
        List<JsonObject> tests = [.. EngineRuns.Parse(Sample, ResourceKind.MicrobiologyTestObservation)];

        // Act / Assert
        foreach (JsonObject test in tests)
        {
            JsonNode value = test["valueCodeableConcept"]!["coding"]![0]!;
            ((string)value["system"]!).ShouldBe(Snomed);
            bool grew = organismsByTest[$"Observation/{test["id"]}"].Any();
            ((string)value["code"]!, (string)value["display"]!).ShouldBe(grew ? ("10828004", "Positive") : ("260385009", "Negative"));
        }

        tests.ShouldContain(t => organismsByTest[$"Observation/{t["id"]}"].Any());
        tests.ShouldContain(t => !organismsByTest[$"Observation/{t["id"]}"].Any());
        organismsByTest.ShouldAllBe(g => g.Select(o => (string)o["valueCodeableConcept"]!["coding"]![0]!["code"]!).Distinct().Count() == g.Count());
        EngineRuns.Parse(Sample, ResourceKind.MicrobiologySusceptibilityObservation).GroupBy(DerivedFrom)
            .ShouldAllBe(g => g.Select(s => (string)s["code"]!["coding"]![0]!["code"]!).Distinct().Count() == g.Count());
    }

    [Theory]
    [InlineData(ResourceKind.MicrobiologyTestObservation, ResourceKind.MicrobiologyOrganismObservation)]
    [InlineData(ResourceKind.MicrobiologyOrganismObservation, ResourceKind.MicrobiologySusceptibilityObservation)]
    public void GivenChainedResults_WhenGenerated_ThenEachParentListsExactlyTheChildrenDerivedFromItAsMembersInOrder(ResourceKind parentKind, ResourceKind childKind)
    {
        // Arrange: children in emission order, grouped by the parent they derive from.
        ILookup<string, string> childrenByParent = EngineRuns.Parse(Sample, childKind).ToLookup(DerivedFrom, child => $"Observation/{child["id"]}");
        List<JsonObject> parents = [.. EngineRuns.Parse(Sample, parentKind)];

        // Act / Assert
        parents.ShouldContain(parent => parent.ContainsKey("hasMember"));
        foreach (JsonObject parent in parents)
        {
            List<string> members = parent["hasMember"] is JsonArray array ? [.. array.Select(member => (string)member!["reference"]!)] : [];
            members.ShouldBe([.. childrenByParent[$"Observation/{parent["id"]}"]]);
        }
    }

    [Fact]
    public void GivenSusceptibilities_WhenGenerated_ThenAShareCarriesAMicInMicrogramsPerMillilitreOnTheSideOfItsInterpretation()
    {
        // Arrange
        List<JsonObject> susceptibilities = [.. EngineRuns.Parse(Sample, ResourceKind.MicrobiologySusceptibilityObservation)];

        // Act
        List<JsonObject> withMic = [.. susceptibilities.Where(s => s.ContainsKey("valueQuantity"))];

        // Assert
        foreach (JsonObject susceptibility in withMic)
        {
            JsonNode mic = susceptibility["valueQuantity"]!;
            ((string)mic["unit"]!).ShouldBe("ug/mL");
            ((string)mic["system"]!).ShouldBe("http://unitsofmeasure.org");
            ((string)mic["code"]!).ShouldBe("ug/mL");
            string interpretation = (string)susceptibility["interpretation"]![0]!["coding"]![0]!["code"]!;
            (decimal Low, decimal High) range = interpretation switch
            {
                "S" => (MicrobiologyProvider.MicDilutions[0], MicrobiologyProvider.MicDilutions[MicrobiologyProvider.LastSusceptibleDilution]),
                "I" => (MicrobiologyProvider.MicDilutions[MicrobiologyProvider.LastSusceptibleDilution + 1], MicrobiologyProvider.MicDilutions[MicrobiologyProvider.LastSusceptibleDilution + 1]),
                _ => (MicrobiologyProvider.MicDilutions[MicrobiologyProvider.LastSusceptibleDilution + 2], MicrobiologyProvider.MicDilutions[^1]),
            };
            decimal value = mic["value"]!.GetValue<decimal>();
            value.ShouldBeInRange(range.Low, range.High);
            string? comparator = (string?)mic["comparator"];
            comparator.ShouldBe(value == MicrobiologyProvider.MicDilutions[0] ? "<=" : value == MicrobiologyProvider.MicDilutions[^1] ? ">=" : null);
        }

        double share = (double)withMic.Count / susceptibilities.Count;
        double tolerance = 4 * Math.Sqrt(MicrobiologyProvider.MicShare * (1 - MicrobiologyProvider.MicShare) / susceptibilities.Count);
        share.ShouldBeInRange(MicrobiologyProvider.MicShare - tolerance, MicrobiologyProvider.MicShare + tolerance);
        withMic.ShouldContain(s => s["valueQuantity"]!["comparator"] != null);
    }

    [Fact]
    public void GivenMicrobiology_WhenGenerated_ThenEveryResultIsEffectiveAtItsSpecimensCollectionWithinTheStay()
    {
        // Arrange
        Dictionary<string, JsonObject> stays = ById(Sample, ResourceKind.HospitalEncounter, "Encounter");
        Dictionary<string, JsonObject> specimens = ById(Sample, ResourceKind.MicrobiologySpecimen, "Specimen");
        Dictionary<string, JsonObject> tests = ById(Sample, ResourceKind.MicrobiologyTestObservation, "Observation");
        Dictionary<string, JsonObject> organisms = ById(Sample, ResourceKind.MicrobiologyOrganismObservation, "Observation");

        // Act / Assert
        foreach (JsonObject result in tests.Values.Concat(organisms.Values).Concat(EngineRuns.Parse(Sample, ResourceKind.MicrobiologySusceptibilityObservation)))
        {
            JsonNode period = stays[Reference(result, "encounter")]["period"]!;
            DateTimeOffset collected = Instant(specimens[Reference(result, "specimen")]["collection"]!["collectedDateTime"]);
            collected.ShouldBeInRange(Instant(period["start"]), Instant(period["end"]));
            Instant(result["effectiveDateTime"]).ShouldBe(collected);
        }
    }

    [Fact]
    public void GivenMicrobiology_WhenGenerated_ThenEachStageIsIssuedAfterTheOneBeforeItByItsTurnaround()
    {
        // Arrange
        Dictionary<string, JsonObject> tests = ById(Sample, ResourceKind.MicrobiologyTestObservation, "Observation");
        Dictionary<string, JsonObject> organisms = ById(Sample, ResourceKind.MicrobiologyOrganismObservation, "Observation");
        List<JsonObject> susceptibilities = [.. EngineRuns.Parse(Sample, ResourceKind.MicrobiologySusceptibilityObservation)];

        // Act: hours from collection to growth, growth to identification, identification to susceptibilities.
        List<double> growth = [.. tests.Values.Select(test => Hours(test["effectiveDateTime"], test["issued"]))];
        List<double> identification = [.. organisms.Values.Select(organism => Hours(tests[DerivedFrom(organism)]["issued"], organism["issued"]))];
        List<double> testing = [.. susceptibilities.Select(s => Hours(organisms[DerivedFrom(s)]["issued"], s["issued"]))];

        // Assert
        growth.ShouldAllBe(hours => hours >= 18 && hours <= 48);
        identification.ShouldAllBe(hours => hours >= 6 && hours <= 24);
        testing.ShouldAllBe(hours => hours >= 16 && hours <= 48);
        susceptibilities.GroupBy(DerivedFrom).ShouldAllBe(panel => panel.Select(s => (string)s["issued"]!).Distinct().Count() == 1, "a panel is reported at once");

        static double Hours(JsonNode? from, JsonNode? to) => (Instant(to) - Instant(from)).TotalHours;
    }

    [Theory]
    [MemberData(nameof(OtherProviderKinds))]
    public void GivenMicrobiologyModelChange_WhenGenerated_ThenOtherProvidersBytesUnchanged(ResourceKind kind)
    {
        // Arrange: an empty kind would make the comparison vacuous.
        IndependenceBase.Value.Get(kind).ShouldNotBeEmpty();

        // Act / Assert
        EngineRuns.Generate(EngineRuns.Patched(MicrobiologyPatch), Seed, 0, IndependencePatients).ToNdjson(kind)
            .ShouldBe(IndependenceBase.Value.ToNdjson(kind));
    }

    [Theory]
    [InlineData(ResourceKind.MicrobiologySpecimen)]
    [InlineData(ResourceKind.MicrobiologyTestObservation)]
    [InlineData(ResourceKind.MicrobiologyOrganismObservation)]
    [InlineData(ResourceKind.MicrobiologySusceptibilityObservation)]
    public void GivenMicrobiologyModelChange_WhenGenerated_ThenMicrobiologyBytesChange(ResourceKind kind) =>
        EngineRuns.Generate(EngineRuns.Patched(MicrobiologyPatch), Seed, 0, IndependencePatients).ToNdjson(kind)
            .ShouldNotBe(IndependenceBase.Value.ToNdjson(kind));

    [Fact]
    public void GivenSusceptibilityShareLowered_WhenGenerated_ThenStillChainedOrganismsKeepTheirSusceptibilitiesAndCulturesAreUnchanged()
    {
        // Arrange
        double share = EngineRuns.GoldenModel.Model.Chains["organismToSusceptibility"].Share / 2;
        EffectiveModel patched = EngineRuns.Patched("{\"chains\":{\"organismToSusceptibility\":{\"share\":" + share.ToString(CultureInfo.InvariantCulture) + "}}}");
        InMemoryResourceWriter baseline = IndependenceBase.Value;

        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(patched, Seed, 0, IndependencePatients);

        // Assert: the cultures and organisms are untouched (an organism's hasMember aside, which lists the panel it still has),
        // and every organism still chained has exactly its old panel.
        foreach (ResourceKind kind in new[] { ResourceKind.MicrobiologySpecimen, ResourceKind.MicrobiologyTestObservation })
        {
            output.ToNdjson(kind).ShouldBe(baseline.ToNdjson(kind));
        }

        Dictionary<string, JsonObject> baseOrganisms = EngineRuns.Parse(baseline, ResourceKind.MicrobiologyOrganismObservation).ToDictionary(o => (string)o["id"]!);
        List<JsonObject> organisms = [.. EngineRuns.Parse(output, ResourceKind.MicrobiologyOrganismObservation)];
        organisms.Count.ShouldBe(baseOrganisms.Count);
        foreach (JsonObject organism in organisms)
        {
            JsonObject before = baseOrganisms[(string)organism["id"]!];
            if (organism.ContainsKey("hasMember"))
            {
                organism.ToJsonString().ShouldBe(before.ToJsonString());
            }

            organism.Remove("hasMember");
            before.Remove("hasMember");
            organism.ToJsonString().ShouldBe(before.ToJsonString());
        }

        Dictionary<string, string> basePanels = Panels(baseline);
        Dictionary<string, string> patchedPanels = Panels(output);
        patchedPanels.ShouldNotBeEmpty();
        patchedPanels.Count.ShouldBeLessThan(basePanels.Count);
        patchedPanels.ShouldAllBe(panel => basePanels[panel.Key] == panel.Value);
    }

    [Fact]
    public void GivenOrganismShareChanged_WhenGenerated_ThenSpecimensUnchanged()
    {
        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(EngineRuns.Patched("""{"chains":{"testToOrganism":{"share":0.1}}}"""), Seed, 0, IndependencePatients);

        // Assert
        output.ToNdjson(ResourceKind.MicrobiologySpecimen).ShouldBe(IndependenceBase.Value.ToNdjson(ResourceKind.MicrobiologySpecimen));
        output.Get(ResourceKind.MicrobiologyOrganismObservation).Count.ShouldBeLessThan(IndependenceBase.Value.Get(ResourceKind.MicrobiologyOrganismObservation).Count);
    }

    [Fact]
    public void GivenMicrobiologyDensityHalved_WhenGenerated_ThenRetainedSpecimensAndTheirResultsKeepTheirBytes()
    {
        // Arrange
        double halved = EngineRuns.GoldenModel.Model.Volumes.Microbiology!.Density / 2;
        EffectiveModel thinned = EngineRuns.Patched("""{"volumes":{"microbiology":{"density":""" + halved.ToString(CultureInfo.InvariantCulture) + "}}}");

        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(thinned, Seed, 0, IndependencePatients);

        // Assert
        foreach (ResourceKind kind in EngineRuns.MicrobiologyKinds)
        {
            IReadOnlyList<byte[]> thinnedKind = output.Get(kind);
            IReadOnlyList<byte[]> baseKind = IndependenceBase.Value.Get(kind);
            thinnedKind.Count.ShouldBeGreaterThan(0, kind.ToString());
            thinnedKind.Count.ShouldBeLessThan(baseKind.Count, kind.ToString());
            HashSet<string> baseLines = [.. baseKind.Select(Convert.ToBase64String)];
            thinnedKind.ShouldAllBe(line => baseLines.Contains(Convert.ToBase64String(line)));
        }
    }

    [Fact]
    public void GivenMicrobiologyChainsAbsent_WhenGenerated_ThenNegativeCulturesOnTheSameSpecimens()
    {
        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(
            EngineRuns.Patched("""{"chains":{"testToOrganism":null,"organismToSusceptibility":null}}"""), Seed, 0, IndependencePatients);

        // Assert
        output.ToNdjson(ResourceKind.MicrobiologySpecimen).ShouldBe(IndependenceBase.Value.ToNdjson(ResourceKind.MicrobiologySpecimen));
        output.Get(ResourceKind.MicrobiologyTestObservation).Count.ShouldBe(IndependenceBase.Value.Get(ResourceKind.MicrobiologyTestObservation).Count);
        EngineRuns.Parse(output, ResourceKind.MicrobiologyTestObservation)
            .ShouldAllBe(t => (string)t["valueCodeableConcept"]!["coding"]![0]!["code"]! == "260385009");
        output.Get(ResourceKind.MicrobiologyOrganismObservation).ShouldBeEmpty();
        output.Get(ResourceKind.MicrobiologySusceptibilityObservation).ShouldBeEmpty();
    }

    [Fact]
    public void GivenMicrobiologyVolumeAbsent_WhenGenerated_ThenNoMicrobiologyKindsAndOthersUnchanged()
    {
        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(EngineRuns.Patched("""{"volumes":{"microbiology":null}}"""), Seed, 0, IndependencePatients);

        // Assert
        EngineRuns.MicrobiologyKinds.ShouldAllBe(kind => output.Get(kind).Count == 0);
        output.ToNdjson(ResourceKind.LabObservation).ShouldBe(IndependenceBase.Value.ToNdjson(ResourceKind.LabObservation));
    }

    [Fact]
    public void GivenTwentyPatients_WhenValidatedAgainstR4_ThenEveryMicrobiologyKindHasNoErrors()
    {
        // Arrange
        InMemoryResourceWriter sample = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, 20);

        // Act
        List<string> errors = [];
        foreach (ResourceKind kind in EngineRuns.MicrobiologyKinds)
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

    private static JsonNode AssertLaboratoryObservation(JsonObject observation)
    {
        ((string)observation["status"]!).ShouldBe("final");
        ((string)observation["category"]![0]!["coding"]![0]!["code"]!).ShouldBe("laboratory");
        JsonNode code = observation["code"]!["coding"]![0]!;
        ((string)code["system"]!).ShouldBe(Loinc);
        return code;
    }

    // Each organism's susceptibility lines, joined in output order, keyed by the organism.
    private static Dictionary<string, string> Panels(InMemoryResourceWriter output) =>
        output.Get(ResourceKind.MicrobiologySusceptibilityObservation)
            .Select(line => (Organism: DerivedFrom((JsonObject)JsonNode.Parse(line)!), Line: Convert.ToBase64String(line)))
            .GroupBy(s => s.Organism)
            .ToDictionary(g => g.Key, g => string.Join('\n', g.Select(s => s.Line)));

    // E[min(round(Q(u) * density), cap)] by the midpoint rule over the uniform draw.
    private static double ExpectedRounded(DistributionSpec spec, double density, int cap)
    {
        const int Steps = 100_000;
        IDistribution distribution = DistributionFactory.Create(spec, "$.spec");
        double total = 0;
        for (int i = 0; i < Steps; i++)
        {
            total += Math.Min(Math.Round(distribution.Sample((i + 0.5) / Steps) * density, MidpointRounding.AwayFromZero), cap);
        }

        return total / Steps;
    }

    private static string DerivedFrom(JsonObject observation) => (string)observation["derivedFrom"]!.AsArray().ShouldHaveSingleItem()!["reference"]!;

    private static string Reference(JsonObject resource, string path) => (string)resource[path]!["reference"]!;

    private static Dictionary<string, JsonObject> ById(InMemoryResourceWriter output, ResourceKind kind, string type) =>
        EngineRuns.Parse(output, kind).ToDictionary(r => $"{type}/{r["id"]}");

    private static HashSet<string> Ids(InMemoryResourceWriter output, ResourceKind kind, string type) =>
        [.. EngineRuns.Parse(output, kind).Select(r => $"{type}/{r["id"]}")];

    private static double Days(JsonObject encounter) =>
        (Instant(encounter["period"]!["end"]) - Instant(encounter["period"]!["start"])).TotalDays;

    private static DateTimeOffset Instant(JsonNode? node) =>
        DateTimeOffset.Parse((string)node!, CultureInfo.InvariantCulture);
}
