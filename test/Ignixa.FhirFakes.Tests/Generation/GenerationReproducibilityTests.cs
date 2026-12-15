// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirFakes.Builders;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Lifecycle;
using Ignixa.FhirFakes.Population;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.Codes;
using Ignixa.FhirFakes.Scenarios.States;
using Ignixa.FhirFakes.Workflow;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Serialization.TestSupport;
using Ignixa.Specification.Generated;
using Shouldly;
using FhirCode = Ignixa.FhirFakes.Scenarios.Codes.FhirCode;

namespace Ignixa.FhirFakes.Tests.Generation;

/// <summary>
/// Every graph entry point is a pure function of (seed, clock, configuration): the same inputs give byte-identical
/// JSON, including ids and <c>meta.lastUpdated</c>, and omitting the seed means seed 0.
/// </summary>
public class GenerationReproducibilityTests
{
    private const string PredefinedScenarioId = "DiabeticPatient";
    private const string WorkflowScenarioId = "DailyAppointmentSchedule";

    private readonly IFhirSchemaProvider _schemaProvider = new R4CoreSchemaProvider();

    private static string ReferenceTimeText => FakeClock.ReferenceTime.UtcDateTime.ToString("o");

    [Fact]
    public void GivenSameSeed_WhenInvokingPredefinedScenarioTwice_ThenOutputIsByteIdentical()
    {
        // Arrange
        var scenario = ScenarioCatalog.Find(PredefinedScenarioId)!;
        var options = new FakeGenerationOptions { Seed = 42 };

        // Act
        var first = ScenarioCatalog.Invoke(scenario, _schemaProvider, options);
        var second = ScenarioCatalog.Invoke(scenario, _schemaProvider, options);

        // Assert
        first.AllResources.Count.ShouldBeGreaterThan(1);
        Serialize(first.AllResources).ShouldBe(Serialize(second.AllResources));
        first.ToBundle().SerializeToString().ShouldBe(second.ToBundle().SerializeToString());
    }

    [Fact]
    public void GivenDifferentSeeds_WhenInvokingPredefinedScenario_ThenOutputDiffers()
    {
        // Arrange
        var scenario = ScenarioCatalog.Find(PredefinedScenarioId)!;

        // Act
        var first = ScenarioCatalog.Invoke(scenario, _schemaProvider, new FakeGenerationOptions { Seed = 1 });
        var second = ScenarioCatalog.Invoke(scenario, _schemaProvider, new FakeGenerationOptions { Seed = 2 });

        // Assert
        first.Patient!.Id.ShouldNotBe(second.Patient!.Id);
        Serialize(first.AllResources).ShouldNotBe(Serialize(second.AllResources));
    }

    [Fact]
    public void GivenNoOptions_WhenInvokingPredefinedScenario_ThenOutputEqualsSeedZeroAtReferenceTime()
    {
        // Arrange
        var scenario = ScenarioCatalog.Find(PredefinedScenarioId)!;

        // Act
        var unseeded = ScenarioCatalog.Invoke(scenario, _schemaProvider);
        var seedZero = ScenarioCatalog.Invoke(scenario, _schemaProvider, new FakeGenerationOptions { Seed = 0 });

        // Assert
        Serialize(unseeded.AllResources).ShouldBe(Serialize(seedZero.AllResources));
        LastUpdated(unseeded.Patient!).ShouldBe(ReferenceTimeText);
    }

    [Fact]
    public void GivenInjectedClock_WhenInvokingPredefinedScenario_ThenTimestampsFollowTheClock()
    {
        // Arrange
        var scenario = ScenarioCatalog.Find(PredefinedScenarioId)!;
        var instant = new DateTimeOffset(2030, 6, 15, 8, 30, 0, TimeSpan.Zero);

        // Act
        var context = ScenarioCatalog.Invoke(scenario, _schemaProvider, new FakeGenerationOptions { Clock = FakeClock.At(instant) });

        // Assert
        context.AllResources.Count.ShouldBeGreaterThan(1);
        context.AllResources.ShouldAllBe(resource => LastUpdated(resource) == instant.UtcDateTime.ToString("o"));
    }

    [Fact]
    public void GivenUnseededScenarioBuilder_WhenBuildingTheSameConfiguration_ThenScenarioEqualsSeedZero()
    {
        // Act
        var unseeded = BuildCustomScenario(new ScenarioBuilder(_schemaProvider));
        var seedZero = BuildCustomScenario(new ScenarioBuilder(_schemaProvider, seed: 0));
        var other = BuildCustomScenario(new ScenarioBuilder(_schemaProvider, seed: 9));

        // Assert
        Serialize(unseeded.AllResources).ShouldBe(Serialize(seedZero.AllResources));
        Serialize(unseeded.AllResources).ShouldNotBe(Serialize(other.AllResources));
    }

    [Fact]
    public void GivenSameSeed_WhenGeneratingPopulationTwice_ThenOutputIsByteIdentical()
    {
        // Act
        var first = new PopulationGenerator(_schemaProvider).Generate("Massachusetts", 2, seed: 7).ToList();
        var second = new PopulationGenerator(_schemaProvider).Generate("Massachusetts", 2, seed: 7).ToList();

        // Assert
        SerializePopulation(first).ShouldBe(SerializePopulation(second));
    }

    [Fact]
    public void GivenDifferentSeeds_WhenGeneratingPopulation_ThenPatientsDiffer()
    {
        // Arrange
        var generator = new PopulationGenerator(_schemaProvider);

        // Act
        var first = generator.Generate("Massachusetts", 1, seed: 1).Single();
        var second = generator.Generate("Massachusetts", 1, seed: 2).Single();

        // Assert
        first.Patient!.Id.ShouldNotBe(second.Patient!.Id);
        Serialize(first.AllResources).ShouldNotBe(Serialize(second.AllResources));
    }

    [Fact]
    public void GivenNoSeed_WhenGeneratingPopulation_ThenOutputEqualsSeedZero()
    {
        // Arrange
        var generator = new PopulationGenerator(_schemaProvider);

        // Act
        var unseeded = generator.Generate("Massachusetts", 1).Single();
        var seedZero = generator.Generate("Massachusetts", 1, seed: 0).Single();

        // Assert
        Serialize(unseeded.AllResources).ShouldBe(Serialize(seedZero.AllResources));
    }

    [Fact]
    public void GivenLargerPopulation_WhenGenerating_ThenEarlierPatientsAreUnchanged()
    {
        // Arrange
        var generator = new PopulationGenerator(_schemaProvider);

        // Act
        var small = generator.Generate("Texas", 1, seed: 11).ToList();
        var large = generator.Generate("Texas", 2, seed: 11).ToList();

        // Assert
        Serialize(small[0].AllResources).ShouldBe(Serialize(large[0].AllResources));
        large[1].Patient!.Id.ShouldNotBe(large[0].Patient!.Id);
    }

    [Fact]
    public void GivenSameSeed_WhenSimulatingLifecycleTwice_ThenOutputIsByteIdentical()
    {
        // Act
        var first = CreateLifecycle().WithSeed(5).SimulateUntilAge(20);
        var second = CreateLifecycle().WithSeed(5).SimulateUntilAge(20);

        // Assert
        first.AllResources.Count.ShouldBeGreaterThan(5);
        Serialize(first.AllResources).ShouldBe(Serialize(second.AllResources));
    }

    [Fact]
    public void GivenSameGenerator_WhenSimulatingTwice_ThenOutputIsByteIdentical()
    {
        // Arrange: a certain onset, so the condition's draws are part of what must repeat
        var generator = CreateLifecycle(asthmaProbability: 1.0).WithSeed(3);

        // Act
        var first = generator.SimulateUntilAge(17);
        var second = generator.SimulateUntilAge(17);

        // Assert
        first.Conditions.Count.ShouldBe(1);
        Serialize(first.AllResources).ShouldBe(Serialize(second.AllResources));
    }

    [Fact]
    public void GivenDifferentSeeds_WhenSimulatingLifecycle_ThenOutputDiffers()
    {
        // Act
        var first = CreateLifecycle().WithSeed(1).SimulateUntilAge(10);
        var second = CreateLifecycle().WithSeed(2).SimulateUntilAge(10);

        // Assert
        first.Patient!.Id.ShouldNotBe(second.Patient!.Id);
    }

    [Fact]
    public void GivenNoSeed_WhenSimulatingLifecycle_ThenOutputEqualsSeedZeroAtReferenceTime()
    {
        // Act
        var unseeded = CreateLifecycle().SimulateUntilAge(10);
        var seedZero = CreateLifecycle().WithSeed(0).SimulateUntilAge(10);

        // Assert
        Serialize(unseeded.AllResources).ShouldBe(Serialize(seedZero.AllResources));
        LastUpdated(unseeded.Patient!).ShouldBe(ReferenceTimeText);
    }

    [Fact]
    public void GivenSameOptions_WhenInvokingWorkflowScenarioTwice_ThenOutputIsByteIdentical()
    {
        // Arrange
        var scenario = WorkflowScenarioCatalog.Find(WorkflowScenarioId)!;

        // Act
        var first = WorkflowScenarioCatalog.Invoke(scenario, _schemaProvider, new WorkflowScenarioOptions { Seed = 4 });
        var second = WorkflowScenarioCatalog.Invoke(scenario, _schemaProvider, new WorkflowScenarioOptions { Seed = 4 });

        // Assert
        first.Graph.AllResources.Count.ShouldBeGreaterThan(1);
        Serialize(first.Graph.AllResources).ShouldBe(Serialize(second.Graph.AllResources));
    }

    [Fact]
    public void GivenDifferentSeeds_WhenInvokingWorkflowScenario_ThenOutputDiffers()
    {
        // Arrange
        var scenario = WorkflowScenarioCatalog.Find(WorkflowScenarioId)!;

        // Act
        var first = WorkflowScenarioCatalog.Invoke(scenario, _schemaProvider, new WorkflowScenarioOptions { Seed = 1 });
        var second = WorkflowScenarioCatalog.Invoke(scenario, _schemaProvider, new WorkflowScenarioOptions { Seed = 2 });

        // Assert
        Serialize(first.Graph.AllResources).ShouldNotBe(Serialize(second.Graph.AllResources));
    }

    [Fact]
    public void GivenNoSeed_WhenInvokingWorkflowScenario_ThenOutputEqualsSeedZeroAtReferenceTime()
    {
        // Arrange
        var scenario = WorkflowScenarioCatalog.Find(WorkflowScenarioId)!;

        // Act
        var unseeded = WorkflowScenarioCatalog.Invoke(scenario, _schemaProvider, new WorkflowScenarioOptions());
        var seedZero = WorkflowScenarioCatalog.Invoke(scenario, _schemaProvider, new WorkflowScenarioOptions { Seed = 0 });

        // Assert
        Serialize(unseeded.Graph.AllResources).ShouldBe(Serialize(seedZero.Graph.AllResources));
        unseeded.Manifest.Seed.ShouldBe(0);
        unseeded.Graph.AllResources.Count.ShouldBeGreaterThan(1);
        unseeded.Graph.AllResources.ShouldAllBe(resource => LastUpdated(resource) == ReferenceTimeText);
    }

    [Fact]
    public void GivenSeveralPractitioners_WhenInvokingWorkflowScenario_ThenResourceIdsAreUnique()
    {
        // Arrange
        var scenario = WorkflowScenarioCatalog.Find(WorkflowScenarioId)!;

        // Act
        var result = WorkflowScenarioCatalog.Invoke(
            scenario,
            _schemaProvider,
            new WorkflowScenarioOptions(),
            new Dictionary<string, object?> { ["practitionerCount"] = 4 });

        // Assert
        result.Graph.AllResources.Count(r => r.ResourceType == "Practitioner").ShouldBe(4);
        var keys = result.Graph.AllResources.Select(r => $"{r.ResourceType}/{r.Id}").ToList();
        keys.Distinct().Count().ShouldBe(keys.Count);
    }

    [Fact]
    public void GivenSameSeed_WhenGeneratingWithSchemaFaker_ThenOutputIsByteIdentical()
    {
        // Act
        var first = new SchemaBasedFhirResourceFaker(_schemaProvider, 5).Generate("Observation");
        var second = new SchemaBasedFhirResourceFaker(_schemaProvider, 5).Generate("Observation");
        var other = new SchemaBasedFhirResourceFaker(_schemaProvider, 6).Generate("Observation");

        // Assert
        first.MutableNode().ToJsonString().ShouldBe(second.MutableNode().ToJsonString());
        first.MutableNode().ToJsonString().ShouldNotBe(other.MutableNode().ToJsonString());
        LastUpdated(first).ShouldBe(ReferenceTimeText);
    }

    [Fact]
    public void GivenSameSeedAtMaximumDensity_WhenGenerating_ThenGeneratedDatesAreReproducibleAndFollowTheClock()
    {
        // Arrange: Maximum density populates Period elements, whose dates Bogus computes relative to its clock
        var clock = FakeClock.At(new DateTimeOffset(2000, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var first = new SchemaBasedFhirResourceFaker(_schemaProvider, 5, clock) { Density = GenerationDensity.Maximum };
        var second = new SchemaBasedFhirResourceFaker(_schemaProvider, 5, clock) { Density = GenerationDensity.Maximum };

        // Act
        var firstNode = first.Generate("Encounter").MutableNode();
        var secondJson = second.Generate("Encounter").MutableNode().ToJsonString();

        // Assert
        firstNode.ToJsonString().ShouldBe(secondJson);
        var start = DateTime.Parse(firstNode["period"]!["start"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);
        start.ShouldBeInRange(new DateTime(1998, 6, 1), new DateTime(2000, 6, 1));
    }

    [Fact]
    public void GivenUnseededSchemaFakers_WhenGenerating_ThenIdsDifferButTimestampsUseReferenceClock()
    {
        // Act
        var first = new SchemaBasedFhirResourceFaker(_schemaProvider).Generate("Patient");
        var second = new SchemaBasedFhirResourceFaker(_schemaProvider).Generate("Patient");

        // Assert
        first.Id.ShouldNotBe(second.Id);
        LastUpdated(first).ShouldBe(ReferenceTimeText);
    }

    [Fact]
    public void GivenSchemaFakerClock_WhenGenerating_ThenLastUpdatedFollowsTheClock()
    {
        // Arrange
        var instant = new DateTimeOffset(2031, 2, 3, 4, 5, 6, TimeSpan.Zero);
        var faker = new SchemaBasedFhirResourceFaker(_schemaProvider, 5) { Clock = FakeClock.At(instant) };

        // Act
        var resource = faker.Generate("Encounter");

        // Assert
        LastUpdated(resource).ShouldBe(instant.UtcDateTime.ToString("o"));
    }

    [Fact]
    public void GivenFactoryThatSamplesDemographics_WhenBuildingTwiceWithSameSeedAndClock_ThenPatientIsByteIdentical()
    {
        // Arrange: FromSeattle samples age, gender and zip code inside the factory, before the state could seed it
        ScenarioContext Build() => new ScenarioBuilder(_schemaProvider, seed: 17)
            .AddState(new PatientBuilderState(builder => builder, schema => PatientBuilderFactory.Create(schema).FromSeattle().WithName()))
            .Build();

        // Act
        var first = Build();
        var second = Build();

        // Assert
        first.Patient!.MutableNode().ToJsonString().ShouldBe(second.Patient!.MutableNode().ToJsonString());
    }

    [Fact]
    public void GivenEnclosingInvocationClock_WhenGeneratingPopulationWithSeedOnly_ThenTheClockIsInherited()
    {
        // Arrange
        var clock = FakeClock.At(new DateTimeOffset(2040, 3, 1, 0, 0, 0, TimeSpan.Zero));
        var generator = new PopulationGenerator(_schemaProvider);
        var expected = generator.Generate("Texas", 1, new FakeGenerationOptions { Seed = 6, Clock = clock }).Single();

        // Act
        ScenarioContext actual;
        using (AmbientGenerationOptions.Use(new FakeGenerationOptions { Seed = 99, Clock = clock }))
        {
            actual = generator.Generate("Texas", 1, seed: 6).Single();
        }

        // Assert
        Serialize(actual.AllResources).ShouldBe(Serialize(expected.AllResources));
    }

    [Fact]
    public void GivenUnnamedHospital_WhenBuildingWithDifferentSeeds_ThenHospitalNamesVary()
    {
        // Act
        var names = Enumerable.Range(1, 12)
            .Select(seed => new ScenarioBuilder(_schemaProvider, seed).WithPatient(age: 40).AddHospital().Build())
            .Select(context => context.CurrentOrganization!.MutableNode()["name"]!.GetValue<string>())
            .ToList();

        // Assert
        names.Distinct().Count().ShouldBeGreaterThan(1);
    }

    [Fact]
    public void GivenNamedHospital_WhenBuilding_ThenTheGivenNameIsUsed()
    {
        // Act
        var context = new ScenarioBuilder(_schemaProvider, seed: 3).WithPatient(age: 40).AddHospital("Lakeside Hospital").Build();

        // Assert
        context.CurrentOrganization!.MutableNode()["name"]!.GetValue<string>().ShouldBe("Lakeside Hospital");
    }

    private ScenarioContext BuildCustomScenario(ScenarioBuilder builder) =>
        builder
            .WithPatient(p => p.WithAge(50))
            .AddFamilyPractitioner()
            .AddHospital()
            .AddWellnessVisit()
            .AddObservation(FhirCode.Observations.BloodGlucose, 80m, 140m, "mg/dL")
            .AddConditionOnset(FhirCode.Conditions.Hypertension)
            .AddMedicationOrder(FhirCode.Medications.Lisinopril10mg)
            .Build();

    private PatientLifecycleGenerator CreateLifecycle(double asthmaProbability = 0.4) =>
        new PatientLifecycleGenerator(_schemaProvider)
            .WithBirthYear(2000)
            .WithGender("female")
            .AddWellnessSchedule(pediatric: true, adult: true)
            .AddImmunizationSchedule()
            .AddProbabilisticCondition(
                "Asthma",
                1..17,
                asthmaProbability,
                sp => new ScenarioBuilder(sp)
                    .AddConditionOnset(FhirCode.Conditions.Asthma)
                    .AddMedicationOrder(FhirCode.Medications.Albuterol));

    private static string LastUpdated(ResourceJsonNode resource) =>
        resource.MutableNode()["meta"]!["lastUpdated"]!.GetValue<string>();

    private static string Serialize(IEnumerable<ResourceJsonNode> resources) =>
        string.Join('\n', resources.Select(resource => resource.MutableNode().ToJsonString()));

    private static string SerializePopulation(IEnumerable<ScenarioContext> population) =>
        string.Join("\n---\n", population.Select(context => Serialize(context.AllResources)));
}
