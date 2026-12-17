// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Providers;

public class ReferenceProviderTests
{
    private const ulong Seed = 42;
    private const int SmallFacility = 4;

    private static readonly EffectiveModel SmallFacilities = EngineRuns.Patched($$$"""{"topology":{"patientsPerFacility":{{{SmallFacility}}}}}""");

    public static TheoryData<string> Models() => new() { "golden", "default" };

    [Fact]
    public void GivenPatientAtFacilityBoundary_WhenFacilityOf_ThenNextFacility()
    {
        // Arrange
        CohortEngine engine = Engine(EngineRuns.GoldenModel);
        int patientsPerFacility = EngineRuns.GoldenModel.Model.Topology.PatientsPerFacility;

        // Act / Assert
        engine.FacilityOf(patientsPerFacility).ShouldBe(1);
        engine.FacilityOf(patientsPerFacility - 1).ShouldBe(0);
        engine.FacilityOf(0).ShouldBe(0);
    }

    [Theory]
    [InlineData(0L, 0L)]
    [InlineData(1L, 1L)]
    [InlineData(4L, 1L)]
    [InlineData(5L, 2L)]
    [InlineData(10L, 3L)]
    [InlineData(long.MaxValue, (long.MaxValue / 4) + 1)]
    public void GivenPatientCount_WhenFacilityCount_ThenFacilitiesHoldingThosePatients(long patients, long expected) =>
        Engine(SmallFacilities).FacilityCount(patients).ShouldBe(expected);

    [Fact]
    public void GivenNegativeIndex_WhenFacilityApisCalled_ThenThrow()
    {
        // Arrange
        CohortEngine engine = Engine(SmallFacilities);

        // Act / Assert
        Should.Throw<ArgumentOutOfRangeException>(() => engine.FacilityOf(-1));
        Should.Throw<ArgumentOutOfRangeException>(() => engine.FacilityCount(-1));
        Should.Throw<ArgumentOutOfRangeException>(() => engine.GenerateReference(-1, new NullResourceWriter()));
    }

    [Fact]
    public void GivenFacility_WhenReferenceGenerated_ThenOneOrganizationTheSiteEveryUnitAndTheCatalog()
    {
        // Arrange
        CohortModel model = EngineRuns.GoldenModel.Model;

        // Act
        InMemoryResourceWriter output = Reference(EngineRuns.GoldenModel, 0);

        // Assert
        model.Topology.Units.Count.ShouldBeGreaterThan(0);
        model.Items.Compound.Count.ShouldBeGreaterThan(0);
        output.Get(ResourceKind.Organization).Count.ShouldBe(1);
        output.Get(ResourceKind.Location).Count.ShouldBe(model.Topology.Units.Count + 1);
        output.Get(ResourceKind.MedicationCatalogEntry).Count.ShouldBe(model.Items.Drug.Count);
        output.Get(ResourceKind.CompoundMedication).Count.ShouldBe(model.Items.Compound.Count);
        ResourceKinds.All.Where(kind => output.Get(kind.Kind).Count > 0).Select(kind => kind.Kind).ShouldBe(EngineRuns.ReferenceKinds);
    }

    [Fact]
    public void GivenNoUnitsDrugsOrCompounds_WhenReferenceGenerated_ThenOnlyOrganizationAndSite()
    {
        // Arrange: without a formulary, nothing may pick from it.
        EffectiveModel bare = EngineRuns.Patched(
            """{"topology":{"units":null},"items":{"drug":null,"compound":null},"volumes":{"medication":null,"edMedication":null,"icuMedication":null}}""");

        // Act
        InMemoryResourceWriter output = Reference(bare, 0);

        // Assert
        output.Get(ResourceKind.Organization).Count.ShouldBe(1);
        output.Get(ResourceKind.Location).Count.ShouldBe(1);
        output.Get(ResourceKind.MedicationCatalogEntry).ShouldBeEmpty();
        output.Get(ResourceKind.CompoundMedication).ShouldBeEmpty();
    }

    [Fact]
    public void GivenPatient_WhenGenerated_ThenManagingOrganizationResolves()
    {
        // Arrange: ten patients over facilities of four span facilities 0, 1 and 2.
        InMemoryResourceWriter run = EngineRuns.GenerateRun(SmallFacilities, Seed, 0, 10);
        Dictionary<string, JsonObject> organizations = EngineRuns.Parse(run, ResourceKind.Organization).ToDictionary(o => $"Organization/{o["id"]}");

        // Act
        List<string> managing = [.. EngineRuns.Parse(run, ResourceKind.Patient).Select(p => (string)p["managingOrganization"]!["reference"]!)];

        // Assert
        organizations.Count.ShouldBe(3);
        managing.Count.ShouldBe(10);
        managing.ShouldAllBe(reference => organizations.ContainsKey(reference));
        for (int i = 0; i < managing.Count; i++)
        {
            managing[i].ShouldBe($"Organization/{ReferenceProvider.OrganizationId(Seed, i / SmallFacility)}");
        }
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(1_000_000L)]
    public void GivenFacility_WhenLocationsGenerated_ThenManagingOrganizationAndPartOfResolveWithinTheFacility(long facility)
    {
        // Arrange
        InMemoryResourceWriter output = Reference(EngineRuns.GoldenModel, facility);
        string organization = $"Organization/{EngineRuns.Parse(output, ResourceKind.Organization).Single()["id"]}";
        List<JsonObject> locations = [.. EngineRuns.Parse(output, ResourceKind.Location)];

        // Act
        JsonObject site = locations.Single(l => l["partOf"] is null);
        List<JsonObject> units = [.. locations.Where(l => l["partOf"] is not null)];

        // Assert
        organization.ShouldBe($"Organization/{ReferenceProvider.OrganizationId(Seed, facility)}");
        locations.ShouldAllBe(l => (string)l["managingOrganization"]!["reference"]! == organization);
        ((string)site["physicalType"]!["coding"]![0]!["code"]!).ShouldBe("bu");
        units.Count.ShouldBe(EngineRuns.GoldenModel.Model.Topology.Units.Count);
        units.ShouldAllBe(u => (string)u["partOf"]!["reference"]! == $"Location/{site["id"]}");
        units.Select(u => (string)u["id"]!).ShouldBe(
            EngineRuns.GoldenModel.Model.Topology.Units.Keys.Select(key => ReferenceProvider.LocationId(Seed, facility, key)),
            ignoreOrder: true);
    }

    [Fact]
    public void GivenUnits_WhenLocationsGenerated_ThenRoleIsTheLocationTypeAndNameAndPhysicalTypeComeFromTheModel()
    {
        // Arrange
        IReadOnlyDictionary<string, UnitSpec> units = EngineRuns.GoldenModel.Model.Topology.Units;
        var roleCodes = new Dictionary<string, string>(StringComparer.Ordinal) { ["ward"] = "HU", ["icu"] = "ICU", ["ed"] = "ER" };

        // Act
        Dictionary<string, JsonObject> byId = EngineRuns.Parse(Reference(EngineRuns.GoldenModel, 0), ResourceKind.Location)
            .ToDictionary(l => (string)l["id"]!);

        // Assert
        units.Values.Select(u => u.Role).Distinct().ShouldBe(["ed", "icu", "ward"], ignoreOrder: true);
        foreach ((string key, UnitSpec unit) in units)
        {
            JsonObject location = byId[ReferenceProvider.LocationId(Seed, 0, key)];
            ((string)location["name"]!).ShouldBe(unit.Name);
            ((string)location["type"]![0]!["coding"]![0]!["code"]!).ShouldBe(roleCodes[unit.Role]);
            ((string)location["physicalType"]!["coding"]![0]!["code"]!).ShouldBe(unit.PhysicalType);
            ((string)location["status"]!).ShouldBe("active");
            ((string)location["mode"]!).ShouldBe("instance");
        }
    }

    [Fact]
    public void GivenSameCode_WhenMedicationIdComputedForPatientsOfAFacility_ThenEqualsThatFacilitysCatalogEntry()
    {
        // Arrange
        CohortEngine engine = Engine(SmallFacilities);
        Dictionary<string, string> facilityOne = CatalogIdsByCode(Reference(SmallFacilities, 1));
        Dictionary<string, string> facilityTwo = CatalogIdsByCode(Reference(SmallFacilities, 2));

        // Act / Assert
        facilityOne.Keys.ShouldBe(SmallFacilities.Model.Items.Drug.Keys, ignoreOrder: true);
        foreach ((string code, string id) in facilityOne)
        {
            for (long patient = SmallFacility; patient < 2 * SmallFacility; patient++)
            {
                ReferenceProvider.MedicationId(Seed, engine.FacilityOf(patient), code).ShouldBe(id);
            }

            facilityTwo[code].ShouldNotBe(id);
        }
    }

    [Fact]
    public void GivenCompound_WhenGenerated_ThenIdIsIndependentOfIngredientOrderAndIngredientsAreCatalogDrugs()
    {
        // Arrange
        IReadOnlyDictionary<string, DrugSpec> drugs = EngineRuns.GoldenModel.Model.Items.Drug;
        CompoundSpec compound = EngineRuns.GoldenModel.Model.Items.Compound.Values.First();

        // Act
        JsonObject emitted = EngineRuns.Parse(Reference(EngineRuns.GoldenModel, 0), ResourceKind.CompoundMedication).First();

        // Assert
        string id = (string)emitted["id"]!;
        id.ShouldBe(ReferenceProvider.CompoundMedicationId(Seed, 0, compound.Ingredients));
        ReferenceProvider.CompoundMedicationId(Seed, 0, [.. compound.Ingredients.Reverse()]).ShouldBe(id);
        ReferenceProvider.CompoundMedicationId(Seed, 1, compound.Ingredients).ShouldNotBe(id);
        emitted["code"].ShouldBeNull();
        ((string)emitted["text"]!["status"]!).ShouldBe("generated");
        ((string)emitted["text"]!["div"]!).ShouldBe($"<div xmlns=\"http://www.w3.org/1999/xhtml\"><p>{compound.Display}</p></div>");
        emitted["ingredient"]!.AsArray().Select(i => (string)i!["itemReference"]!["reference"]!)
            .ShouldBe(compound.Ingredients.Select(code => $"Medication/{ReferenceProvider.MedicationId(Seed, 0, code)}"));
        HashSet<string> catalog = [.. EngineRuns.Parse(Reference(EngineRuns.GoldenModel, 0), ResourceKind.MedicationCatalogEntry).Select(m => (string)m["id"]!)];
        compound.Ingredients.ShouldAllBe(code => drugs.ContainsKey(code) && catalog.Contains(ReferenceProvider.MedicationId(Seed, 0, code)));
    }

    [Fact]
    public void GivenFacility_WhenGeneratedTwiceOrByAnotherEngine_ThenIdenticalBytes()
    {
        // Arrange
        CohortEngine engine = Engine(SmallFacilities);
        var first = new InMemoryResourceWriter();
        var second = new InMemoryResourceWriter();
        var third = new InMemoryResourceWriter();

        // Act
        engine.GenerateReference(2, first);
        engine.GeneratePatient(9, new NullResourceWriter());
        engine.GenerateReference(2, second);
        Engine(SmallFacilities).GenerateReference(2, third);

        // Assert
        EngineRuns.Render(second).ShouldBe(EngineRuns.Render(first));
        EngineRuns.Render(third).ShouldBe(EngineRuns.Render(first));
        EngineRuns.Render(Reference(SmallFacilities, 1)).ShouldNotBe(EngineRuns.Render(first));
    }

    [Fact]
    public void GivenReferenceGenerated_WhenPatientGeneratedAfter_ThenPatientBytesUnchanged()
    {
        // Arrange
        CohortEngine engine = Engine(SmallFacilities);
        var after = new InMemoryResourceWriter();

        // Act
        engine.GenerateReference(1, new NullResourceWriter());
        engine.GeneratePatient(5, after);

        // Assert
        EngineRuns.Render(after).ShouldBe(EngineRuns.PerPatient(SmallFacilities, Seed, 5..6).Single());
    }

    [Theory]
    [MemberData(nameof(Models))]
    public void GivenReferenceKinds_WhenValidatedAgainstR4_ThenNoErrors(string name)
    {
        // Arrange
        EffectiveModel model = name == "default" ? ModelLoader.LoadDefault() : EngineRuns.GoldenModel;
        InMemoryResourceWriter output = Reference(model, 3);

        // Act
        List<string> errors = [];
        foreach (ResourceKind kind in EngineRuns.ReferenceKinds)
        {
            output.Get(kind).ShouldNotBeEmpty($"{kind} should be sampled");
            foreach (byte[] resource in output.Get(kind))
            {
                errors.AddRange(R4Validator.Errors(resource));
            }
        }

        // Assert
        errors.ShouldBeEmpty();
    }

    private static CohortEngine Engine(EffectiveModel model) => CohortEngine.Create(model, new EngineOptions(Seed));

    private static InMemoryResourceWriter Reference(EffectiveModel model, long facility)
    {
        var writer = new InMemoryResourceWriter();
        Engine(model).GenerateReference(facility, writer);
        return writer;
    }

    private static Dictionary<string, string> CatalogIdsByCode(InMemoryResourceWriter output) =>
        EngineRuns.Parse(output, ResourceKind.MedicationCatalogEntry)
            .ToDictionary(m => (string)m["code"]!["coding"]![0]!["code"]!, m => (string)m["id"]!);
}
