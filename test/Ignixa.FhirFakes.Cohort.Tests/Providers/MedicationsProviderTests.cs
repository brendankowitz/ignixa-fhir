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

namespace Ignixa.FhirFakes.Cohort.Tests.Providers;

public class MedicationsProviderTests
{
    private const ulong Seed = 42;
    private const int Patients = 200;
    private const int IndependencePatients = 40;
    private const string RxNorm = "http://www.nlm.nih.gov/research/umls/rxnorm";

    // Only hospital requests and their chains: every other group is independent of them and would only cost memory.
    private const string RequestsOnly = """
        {"volumes":{"lab":null,"chart":null,"diagnosis":null,"edDiagnosis":null,"procedure":null,"edProcedure":null,
          "procedureEvent":null,"edMedication":null,"edMedicationStatement":null,"icuMedication":null}}
        """;

    private const string MedicationPatch =
        """{"items":{"drug":{"161":{"weight":9}}},"volumes":{"medication":{"density":2},"icuMedication":{"density":2}},"chains":{"requestToDispense":{"share":0.5}}}""";

    private static readonly InMemoryResourceWriter Sample = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, Patients);

    // The shipped default model's chains, with requests thinned: the shares are per request, so density leaves them be.
    private static readonly Lazy<EffectiveModel> DefaultRequestsModel = new(() => ModelLoader.Load(
    [
        new ModelLayer("default", ModelLoader.LoadDefault().Merged),
        new ModelLayer("requests-only", (JsonObject)JsonNode.Parse(RequestsOnly)!),
        new ModelLayer("thin", (JsonObject)JsonNode.Parse("""{"volumes":{"medication":{"density":0.25}}}""")!),
    ]));

    private static readonly Lazy<InMemoryResourceWriter> DefaultTwoThousand =
        new(() => EngineRuns.Generate(DefaultRequestsModel.Value, Seed, 0, 2_000));

    private static readonly Lazy<InMemoryResourceWriter> IndependenceBase =
        new(() => EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, IndependencePatients));

    [Fact]
    public void GivenDefaultModel_WhenTwoThousandPatientsGenerated_ThenRequestToDispenseShareIsHeadline() =>
        ChainShare(DefaultTwoThousand.Value, ResourceKind.HospitalMedicationDispense, "authorizingPrescription").ShouldBe(0.81, 0.02);

    [Fact]
    public void GivenDefaultModel_WhenTwoThousandPatientsGenerated_ThenRequestToAdministrationShareIsHeadline() =>
        ChainShare(DefaultTwoThousand.Value, ResourceKind.HospitalMedicationAdministration, "request").ShouldBe(0.39, 0.02);

    [Fact]
    public void GivenDispensedOrders_WhenTwoThousandPatientsGenerated_ThenDispensesPerOrderFollowChildren()
    {
        // Arrange
        ChainSpec spec = ModelLoader.LoadDefault().Model.Chains[ChainNames.RequestToDispense];

        // Act
        double mean = EngineRuns.Parse(DefaultTwoThousand.Value, ResourceKind.HospitalMedicationDispense).GroupBy(r => RequestOf(r, "authorizingPrescription")).Average(g => g.Count());

        // Assert
        double expected = ExpectedRounded(spec.Children, density: 1);
        mean.ShouldBe(expected, expected * 0.05);
    }

    [Fact]
    public void GivenAdministeredOrders_WhenTwoThousandPatientsGenerated_ThenDosesFollowChildrenAsFarAsTheStayLeavesTime()
    {
        // Arrange
        CohortModel model = DefaultRequestsModel.Value.Model;
        ChainSpec spec = model.Chains[ChainNames.RequestToAdministration];
        int most = (int)spec.Children.Knots![^2];
        Dictionary<string, JsonObject> stays = EngineRuns.Parse(DefaultTwoThousand.Value, ResourceKind.HospitalEncounter).ToDictionary(e => $"Encounter/{e["id"]}");
        Dictionary<string, int> given = EngineRuns.Parse(DefaultTwoThousand.Value, ResourceKind.HospitalMedicationAdministration).CountBy(a => RequestOf(a, "request")).ToDictionary();

        // Act: each administered order with the doses its frequency has due from the order to the discharge.
        List<(int Given, int Due)> orders =
        [
            .. EngineRuns.Parse(DefaultTwoThousand.Value, ResourceKind.MedicationRequest)
                .Where(r => r["dosageInstruction"] != null && ((string)r["authoredOn"]!).Contains('T', StringComparison.Ordinal) && given.ContainsKey($"MedicationRequest/{r["id"]}"))
                .Select(r => (
                    given[$"MedicationRequest/{r["id"]}"],
                    1 + (int)((Instant(stays[Reference(r, "encounter")]["period"]!["end"]) - Instant(r["authoredOn"])).TotalDays
                        * DosingFrequency.DosesPerDay(((string)r["dosageInstruction"]![0]!["text"]!).Split(' ')[^1])!.Value))),
        ];

        // Assert
        orders.ShouldAllBe(order => order.Given <= order.Due);
        List<(int Given, int Due)> unhurried = [.. orders.Where(order => order.Due >= most)];
        unhurried.Count.ShouldBeGreaterThan(1_000);
        double expected = ExpectedRounded(spec.Children, density: 1, cap: most);
        unhurried.Average(order => Math.Min(order.Given, most)).ShouldBe(expected, expected * 0.05);
    }

    [Fact]
    public void GivenAdministrationChainChange_WhenGenerated_ThenOrdersAndDispensesAreUnchanged()
    {
        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(
            EngineRuns.Patched("""{"chains":{"requestToAdministration":{"share":1,"children":{"family":"const","value":9,"knots":null}}}}"""), Seed, 0, IndependencePatients);

        // Assert
        output.ToNdjson(ResourceKind.HospitalMedicationAdministration).ShouldNotBe(IndependenceBase.Value.ToNdjson(ResourceKind.HospitalMedicationAdministration));
        output.ToNdjson(ResourceKind.MedicationRequest).ShouldBe(IndependenceBase.Value.ToNdjson(ResourceKind.MedicationRequest));
        output.ToNdjson(ResourceKind.HospitalMedicationDispense).ShouldBe(IndependenceBase.Value.ToNdjson(ResourceKind.HospitalMedicationDispense));
    }

    [Fact]
    public void GivenTwoThousandPatients_WhenGenerated_ThenRequestsPerStayFollowVolumesByLosBin()
    {
        // Arrange
        CohortModel model = DefaultRequestsModel.Value.Model;
        VolumeGroup volume = model.Volumes.Medication!;
        var binner = new LosBinner(model.Topology.LosBins);
        Dictionary<string, int> perEncounter = EngineRuns.Parse(DefaultTwoThousand.Value, ResourceKind.MedicationRequest)
            .GroupBy(r => (string)r["encounter"]!["reference"]!)
            .ToDictionary(g => g.Key, g => g.Count());

        // Act
        Dictionary<string, double> observed = EngineRuns.Parse(DefaultTwoThousand.Value, ResourceKind.HospitalEncounter)
            .GroupBy(e => binner.Bin(Days(e)))
            .ToDictionary(g => g.Key, g => g.Average(e => perEncounter.GetValueOrDefault($"Encounter/{e["id"]}")));

        // Assert
        observed.Keys.ShouldBe(model.Topology.LosBins.Keys, ignoreOrder: true);
        foreach ((string bin, double mean) in observed)
        {
            double expected = ExpectedRounded(volume.Counts[bin], volume.Density);
            mean.ShouldBe(expected, expected * 0.05, $"requests per stay in bin {bin}");
        }
    }

    [Theory]
    [InlineData(ResourceKind.HospitalMedicationDispense, "authorizingPrescription", "context")]
    [InlineData(ResourceKind.HospitalMedicationAdministration, "request", "context")]
    public void GivenChildren_WhenGenerated_ThenTheirRequestIsSamePatientSameStay(ResourceKind kind, string requestPath, string encounterPath)
    {
        // Arrange
        Dictionary<string, JsonObject> requests = EngineRuns.Parse(Sample, ResourceKind.MedicationRequest).ToDictionary(r => $"MedicationRequest/{r["id"]}");
        List<JsonObject> children = [.. EngineRuns.Parse(Sample, kind)];

        // Act / Assert
        children.ShouldNotBeEmpty();
        foreach (JsonObject child in children)
        {
            JsonObject request = requests[RequestOf(child, requestPath)];
            Reference(request, "subject").ShouldBe(Reference(child, "subject"));
            Reference(request, "encounter").ShouldBe(Reference(child, encounterPath));
        }
    }

    [Fact]
    public void GivenRequests_WhenGenerated_ThenOrderedWithinTheirStayAndChildrenFollowTheOrderWithinTheStay()
    {
        // Arrange
        Dictionary<string, JsonObject> stays = EncountersById(ResourceKind.HospitalEncounter);
        Dictionary<string, JsonObject> requests = EngineRuns.Parse(Sample, ResourceKind.MedicationRequest).ToDictionary(r => $"MedicationRequest/{r["id"]}");

        // Act / Assert
        requests.ShouldNotBeEmpty();
        foreach (JsonObject request in requests.Values)
        {
            JsonNode period = stays[Reference(request, "encounter")]["period"]!;
            Instant(request["authoredOn"]).ShouldBeInRange(Instant(period["start"]), Instant(period["end"]));
        }

        foreach ((ResourceKind kind, string requestPath, string timePath) in new[]
        {
            (ResourceKind.HospitalMedicationDispense, "authorizingPrescription", "whenHandedOver"),
            (ResourceKind.HospitalMedicationAdministration, "request", "effectiveDateTime"),
        })
        {
            List<JsonObject> children = [.. EngineRuns.Parse(Sample, kind)];
            children.ShouldNotBeEmpty();
            foreach (JsonObject child in children)
            {
                child["effectivePeriod"].ShouldBeNull();
                JsonObject request = requests[RequestOf(child, requestPath)];
                JsonNode period = stays[Reference(request, "encounter")]["period"]!;
                Instant(child[timePath]).ShouldBeInRange(Instant(request["authoredOn"]), Instant(period["end"]));
            }
        }
    }

    [Fact]
    public void GivenEdDispenses_WhenGenerated_ThenStandaloneWithinTheEdVisit()
    {
        // Arrange
        Dictionary<string, JsonObject> visits = EncountersById(ResourceKind.EdEncounter);
        List<JsonObject> dispenses = [.. EngineRuns.Parse(Sample, ResourceKind.EdMedicationDispense)];

        // Act / Assert
        dispenses.ShouldNotBeEmpty();
        foreach (JsonObject dispense in dispenses)
        {
            dispense["authorizingPrescription"].ShouldBeNull();
            JsonObject visit = visits[Reference(dispense, "context")];
            Reference(visit, "subject").ShouldBe(Reference(dispense, "subject"));
            Instant(dispense["whenHandedOver"]).ShouldBeInRange(Instant(visit["period"]!["start"]), Instant(visit["period"]!["end"]));
        }
    }

    [Fact]
    public void GivenEdStatements_WhenGenerated_ThenHomeMedicationsAssertedOncePerVisitWithinIt()
    {
        // Arrange
        Dictionary<string, JsonObject> visits = EncountersById(ResourceKind.EdEncounter);
        IReadOnlyDictionary<string, CodedItemSpec> homeMedications = EngineRuns.GoldenModel.Model.Items.HomeMedication;
        List<JsonObject> statements = [.. EngineRuns.Parse(Sample, ResourceKind.EdMedicationStatement)];

        // Act / Assert
        statements.ShouldNotBeEmpty();
        foreach (JsonObject statement in statements)
        {
            ((string)statement["status"]!).ShouldBe("active");
            JsonNode coding = statement["medicationCodeableConcept"]!["coding"]![0]!;
            ((string)coding["system"]!).ShouldBe(RxNorm);
            homeMedications[(string)coding["code"]!].Display.ShouldBe((string)coding["display"]!);
            JsonObject visit = visits[Reference(statement, "context")];
            Reference(visit, "subject").ShouldBe(Reference(statement, "subject"));
            Instant(statement["dateAsserted"]).ShouldBeInRange(Instant(visit["period"]!["start"]), Instant(visit["period"]!["end"]));
        }

        statements.GroupBy(s => Reference(s, "context")).ShouldAllBe(g =>
            g.Select(s => (string)s["dateAsserted"]!).Distinct().Count() == 1
            && g.Select(s => (string)s["medicationCodeableConcept"]!["coding"]![0]!["code"]!).Distinct().Count() == g.Count());
    }

    [Fact]
    public void GivenIcuAdministrations_WhenGenerated_ThenStandaloneWithInstantOrPeriodInsideIcuStay()
    {
        // Arrange
        Dictionary<string, JsonObject> icuStays = EncountersById(ResourceKind.IcuEncounter);
        List<JsonObject> administrations = [.. EngineRuns.Parse(Sample, ResourceKind.IcuMedicationAdministration)];

        // Act / Assert
        administrations.ShouldNotBeEmpty();
        foreach (JsonObject administration in administrations)
        {
            administration["request"].ShouldBeNull();
            JsonObject stay = icuStays[Reference(administration, "context")];
            Reference(stay, "subject").ShouldBe(Reference(administration, "subject"));
            DateTimeOffset start = Instant(administration["effectivePeriod"]?["start"] ?? administration["effectiveDateTime"]);
            DateTimeOffset end = Instant(administration["effectivePeriod"]?["end"] ?? administration["effectiveDateTime"]);
            start.ShouldBeInRange(Instant(stay["period"]!["start"]), end);
            end.ShouldBeLessThanOrEqualTo(Instant(stay["period"]!["end"]));
        }
    }

    [Fact]
    public void GivenZeroLengthIcuStays_WhenGenerated_ThenIcuAdministrationsAreZeroLengthAtIcuStart()
    {
        // Arrange
        InMemoryResourceWriter output = EngineRuns.Generate(
            EngineRuns.Patched("""{"topology":{"icuLosDays":{"family":"const","value":0,"knots":null}}}"""), Seed, 0, 40);
        Dictionary<string, JsonObject> icuStays = EngineRuns.Parse(output, ResourceKind.IcuEncounter).ToDictionary(e => $"Encounter/{e["id"]}");
        List<JsonObject> administrations = [.. EngineRuns.Parse(output, ResourceKind.IcuMedicationAdministration)];

        // Act / Assert
        administrations.ShouldNotBeEmpty();
        foreach (JsonObject administration in administrations)
        {
            string icuStart = (string)icuStays[Reference(administration, "context")]["period"]!["start"]!;
            if (administration["effectivePeriod"] is { } period)
            {
                ((string)period["start"]!).ShouldBe(icuStart);
                ((string)period["end"]!).ShouldBe(icuStart);
            }
            else
            {
                ((string)administration["effectiveDateTime"]!).ShouldBe(icuStart);
            }
        }
    }

    [Fact]
    public void GivenPatientsAcrossFacilities_WhenGenerated_ThenEveryMedicationReferenceIsInThePatientsFacilityCatalog()
    {
        // Arrange: facilities of 7 patients, so 30 patients span five facilities.
        const int PatientsPerFacility = 7;
        EffectiveModel model = EngineRuns.Patched("""{"topology":{"patientsPerFacility":7}}""");
        CohortEngine engine = CohortEngine.Create(model, new EngineOptions(Seed));
        var catalogs = new List<HashSet<string>>();
        HashSet<string> compounds = [];
        for (int facility = 0; facility < 5; facility++)
        {
            var reference = new InMemoryResourceWriter();
            engine.GenerateReference(facility, reference);
            catalogs.Add([.. new[] { ResourceKind.MedicationCatalogEntry, ResourceKind.CompoundMedication }
                .SelectMany(kind => EngineRuns.Parse(reference, kind)).Select(m => $"Medication/{m["id"]}")]);
            compounds.UnionWith(EngineRuns.Parse(reference, ResourceKind.CompoundMedication).Select(m => $"Medication/{m["id"]}"));
        }

        List<string> all = [];
        for (int patient = 0; patient < 30; patient++)
        {
            // Act
            var writer = new InMemoryResourceWriter();
            engine.GeneratePatient(patient, writer);
            List<string> references = MedicationReferences(writer);

            // Assert
            references.ShouldAllBe(reference => catalogs[patient / PatientsPerFacility].Contains(reference));
            all.AddRange(references);
        }

        all.ShouldContain(reference => compounds.Contains(reference), "the formulary picks compounds as well as drugs");
        all.ShouldContain(reference => !compounds.Contains(reference));
    }

    [Fact]
    public void GivenDrugWeightZero_WhenGenerated_ThenDrugNeverReferencedOrCoded()
    {
        // Arrange: acetaminophen is common at its golden weight, so its absence is not luck.
        string acetaminophen = $"Medication/{CatalogId("161")}";
        MedicationReferences(Sample).ShouldContain(acetaminophen);
        MedicationCodes(Sample).ShouldContain("161");

        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(EngineRuns.Patched("""{"items":{"drug":{"161":{"weight":0}}}}"""), Seed, 0, Patients);

        // Assert
        MedicationReferences(output).ShouldNotContain(acetaminophen);
        MedicationReferences(output).ShouldNotBeEmpty();
        MedicationCodes(output).ShouldNotContain("161");
        MedicationCodes(output).ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData(ResourceKind.Patient)]
    [InlineData(ResourceKind.HospitalEncounter)]
    [InlineData(ResourceKind.EdEncounter)]
    [InlineData(ResourceKind.IcuEncounter)]
    [InlineData(ResourceKind.LabSpecimen)]
    [InlineData(ResourceKind.HospitalCondition)]
    [InlineData(ResourceKind.EdCondition)]
    [InlineData(ResourceKind.HospitalProcedure)]
    [InlineData(ResourceKind.EdProcedure)]
    [InlineData(ResourceKind.IcuProcedure)]
    [InlineData(ResourceKind.LabObservation)]
    [InlineData(ResourceKind.MicrobiologySpecimen)]
    [InlineData(ResourceKind.MicrobiologyTestObservation)]
    [InlineData(ResourceKind.MicrobiologyOrganismObservation)]
    [InlineData(ResourceKind.MicrobiologySusceptibilityObservation)]
    [InlineData(ResourceKind.EdObservation)]
    [InlineData(ResourceKind.EdVitalSignsObservation)]
    [InlineData(ResourceKind.IcuOutputObservation)]
    [InlineData(ResourceKind.IcuProcedureDatetimeObservation)]
    [InlineData(ResourceKind.IcuChartObservation)]
    public void GivenMedicationModelChange_WhenGenerated_ThenOtherProvidersBytesUnchanged(ResourceKind kind)
    {
        // Arrange: an empty kind would make the comparison vacuous.
        IndependenceBase.Value.Get(kind).ShouldNotBeEmpty();

        // Act / Assert
        EngineRuns.Generate(EngineRuns.Patched(MedicationPatch), Seed, 0, IndependencePatients).ToNdjson(kind)
            .ShouldBe(IndependenceBase.Value.ToNdjson(kind));
    }

    [Theory]
    [InlineData(ResourceKind.MedicationRequest)]
    [InlineData(ResourceKind.HospitalMedicationDispense)]
    [InlineData(ResourceKind.IcuMedicationAdministration)]
    public void GivenMedicationModelChange_WhenGenerated_ThenPatchedKindBytesChange(ResourceKind kind) =>
        EngineRuns.Generate(EngineRuns.Patched(MedicationPatch), Seed, 0, IndependencePatients).ToNdjson(kind)
            .ShouldNotBe(IndependenceBase.Value.ToNdjson(kind));

    [Theory]
    [InlineData(ResourceKind.MedicationRequest)]
    [InlineData(ResourceKind.HospitalMedicationAdministration)]
    [InlineData(ResourceKind.EdMedicationDispense)]
    [InlineData(ResourceKind.EdMedicationStatement)]
    [InlineData(ResourceKind.IcuMedicationAdministration)]
    public void GivenDispenseChainChange_WhenGenerated_ThenOtherMedicationKindBytesUnchanged(ResourceKind kind)
    {
        // Arrange
        IndependenceBase.Value.Get(kind).ShouldNotBeEmpty();
        EffectiveModel patched = EngineRuns.Patched("""{"chains":{"requestToDispense":{"share":0.3,"children":{"family":"const","value":4,"knots":null}}}}""");

        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(patched, Seed, 0, IndependencePatients);

        // Assert
        output.ToNdjson(ResourceKind.HospitalMedicationDispense).ShouldNotBe(IndependenceBase.Value.ToNdjson(ResourceKind.HospitalMedicationDispense));
        output.ToNdjson(kind).ShouldBe(IndependenceBase.Value.ToNdjson(kind));
    }

    [Fact]
    public void GivenMedicationDensityHalved_WhenGenerated_ThenRetainedRequestsAndTheirChildrenKeepTheirBytes()
    {
        // Arrange
        double halved = EngineRuns.GoldenModel.Model.Volumes.Medication!.Density / 2;
        EffectiveModel thinned = EngineRuns.Patched("""{"volumes":{"medication":{"density":""" + halved.ToString(CultureInfo.InvariantCulture) + "}}}");

        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(thinned, Seed, 0, IndependencePatients);

        // Assert
        foreach (ResourceKind kind in new[] { ResourceKind.MedicationRequest, ResourceKind.HospitalMedicationDispense, ResourceKind.HospitalMedicationAdministration })
        {
            IReadOnlyList<byte[]> thinnedKind = output.Get(kind);
            IReadOnlyList<byte[]> baseKind = IndependenceBase.Value.Get(kind);
            thinnedKind.Count.ShouldBeGreaterThan(0);
            thinnedKind.Count.ShouldBeLessThan(baseKind.Count);
            HashSet<string> baseLines = [.. baseKind.Select(Convert.ToBase64String)];
            thinnedKind.ShouldAllBe(line => baseLines.Contains(Convert.ToBase64String(line)));
        }
    }

    [Fact]
    public void GivenChainsAbsent_WhenGenerated_ThenRequestsWithoutChildren()
    {
        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(EngineRuns.Patched("""{"chains":null}"""), Seed, 0, IndependencePatients);

        // Assert
        output.ToNdjson(ResourceKind.MedicationRequest).ShouldBe(IndependenceBase.Value.ToNdjson(ResourceKind.MedicationRequest));
        output.Get(ResourceKind.HospitalMedicationDispense).ShouldBeEmpty();
        output.Get(ResourceKind.HospitalMedicationAdministration).ShouldBeEmpty();
    }

    [Fact]
    public void GivenMedicationVolumesAbsent_WhenGenerated_ThenNoMedicationKindsAndOthersUnchanged()
    {
        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(
            EngineRuns.Patched("""{"volumes":{"medication":null,"edMedication":null,"edMedicationStatement":null,"icuMedication":null}}"""),
            Seed,
            0,
            IndependencePatients);

        // Assert
        MedicationKinds.ShouldAllBe(kind => output.Get(kind).Count == 0);
        output.ToNdjson(ResourceKind.LabObservation).ShouldBe(IndependenceBase.Value.ToNdjson(ResourceKind.LabObservation));
    }

    private static IEnumerable<ResourceKind> MedicationKinds => EngineRuns.MedicationKinds;

    private static double ChainShare(InMemoryResourceWriter output, ResourceKind childKind, string requestPath)
    {
        int requests = output.Get(ResourceKind.MedicationRequest).Count;
        requests.ShouldBeGreaterThan(1_000);
        int chained = EngineRuns.Parse(output, childKind).Select(r => RequestOf(r, requestPath)).Distinct().Count();
        return chained / (double)requests;
    }

    // E[min(round(Q(u) * density), cap)] by the midpoint rule over the uniform draw.
    private static double ExpectedRounded(DistributionSpec spec, double density, int cap = int.MaxValue)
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

    private static string CatalogId(string code)
    {
        var reference = new InMemoryResourceWriter();
        CohortEngine.Create(EngineRuns.GoldenModel, new EngineOptions(Seed)).GenerateReference(0, reference);
        return (string)EngineRuns.Parse(reference, ResourceKind.MedicationCatalogEntry)
            .Single(m => (string)m["code"]!["coding"]![0]!["code"]! == code)["id"]!;
    }

    // Only orders reference the catalog; every other kind codes its medication inline.
    private static List<string> MedicationReferences(InMemoryResourceWriter output) =>
        [.. EngineRuns.Parse(output, ResourceKind.MedicationRequest).Where(r => r["medicationReference"] != null).Select(r => Reference(r, "medicationReference"))];

    private static List<string> MedicationCodes(InMemoryResourceWriter output) =>
        [.. MedicationKinds.Where(kind => kind != ResourceKind.EdMedicationStatement)
            .SelectMany(kind => EngineRuns.Parse(output, kind))
            .Where(r => r["medicationCodeableConcept"]?["coding"] != null)
            .Select(r => (string)r["medicationCodeableConcept"]!["coding"]![0]!["code"]!)];

    private static string RequestOf(JsonObject child, string path) => child[path] switch
    {
        JsonArray array => (string)array[0]!["reference"]!,
        JsonNode node => (string)node["reference"]!,
        null => throw new InvalidOperationException($"{child["id"]} has no {path}."),
    };

    private static string Reference(JsonObject resource, string path) => (string)resource[path]!["reference"]!;

    private static Dictionary<string, JsonObject> EncountersById(ResourceKind kind) =>
        EngineRuns.Parse(Sample, kind).ToDictionary(e => $"Encounter/{e["id"]}");

    private static double Days(JsonObject encounter) =>
        (Instant(encounter["period"]!["end"]) - Instant(encounter["period"]!["start"])).TotalDays;

    private static DateTimeOffset Instant(JsonNode? node) =>
        DateTimeOffset.Parse((string)node!, CultureInfo.InvariantCulture);
}
