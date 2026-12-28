// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Reflection;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.Builders;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Lifecycle;
using Ignixa.FhirFakes.Population;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.Codes;
using Ignixa.FhirFakes.Scenarios.States;
using Ignixa.Serialization;
using Ignixa.Serialization.TestSupport;
using Ignixa.Specification.Generated;
using Shouldly;
using FhirCode = Ignixa.FhirFakes.Scenarios.Codes.FhirCode;

namespace Ignixa.FhirFakes.Tests.Generation;

/// <summary>
/// Reproducible ids must still be distinct where generated graphs are distinct, so their output can share one store.
/// </summary>
public class GenerationIdentityTests
{
    private static readonly IFhirSchemaProvider Schema = new R4CoreSchemaProvider();

    [Fact]
    public void GivenTwoCatalogScenariosWithOneSeed_WhenInvoked_ThenPatientIdsDiffer()
    {
        // Act
        string diabetic = PatientId(ScenarioCatalog.Invoke(ScenarioCatalog.Find("DiabeticPatient")!, Schema));
        string hypertensive = PatientId(ScenarioCatalog.Invoke(ScenarioCatalog.Find("HypertensivePatient")!, Schema));

        // Assert
        diabetic.ShouldNotBe(hypertensive);
    }

    [Fact]
    public void GivenTwoLifecyclesWithOneSeedAndDistinctEntityScopes_WhenSimulated_ThenPatientIdsDiffer()
    {
        // Act
        string first = PatientId(new PatientLifecycleGenerator(Schema).WithSeed(5).WithEntityScope("population-patient/0").SimulateUntilAge(3));
        string second = PatientId(new PatientLifecycleGenerator(Schema).WithSeed(5).WithEntityScope("population-patient/1").SimulateUntilAge(3));

        // Assert
        first.ShouldNotBe(second);
    }

    [Fact]
    public void GivenNullThirdArgument_WhenInvoked_ThenBindsToTheParameterOverridesOverload()
    {
        // Act
        ScenarioContext context = ScenarioCatalog.Invoke(ScenarioCatalog.Find("DiabeticPatient")!, Schema, null);

        // Assert
        context.Patient.ShouldNotBeNull();
    }

    [Fact]
    public void GivenTwoLifecyclesWithOneSeedAndDifferentDemographics_WhenSimulated_ThenPatientIdsDiffer()
    {
        // Act
        string first = PatientId(new PatientLifecycleGenerator(Schema).WithBirthYear(1980).WithGender("female").SimulateUntilAge(3));
        string second = PatientId(new PatientLifecycleGenerator(Schema).WithBirthYear(2005).WithGender("female").SimulateUntilAge(3));

        // Assert
        first.ShouldNotBe(second);
    }

    [Fact]
    public void GivenPopulationsOfTwoStatesWithOneSeed_WhenGenerated_ThenFirstPatientIdsDiffer()
    {
        // Arrange
        var generator = new PopulationGenerator(Schema);

        // Act
        string texas = PatientId(generator.Generate("Texas", 1, seed: 3).Single());
        string washington = PatientId(generator.Generate("Washington", 1, seed: 3).Single());

        // Assert
        texas.ShouldNotBe(washington);
    }

    [Fact]
    public void GivenBuilderFactorySetsPatientId_WhenScenarioBuilt_ThenFactoryIdIsKept()
    {
        // Act
        ScenarioContext context = new ScenarioBuilder(Schema, 11)
            .AddState(new PatientBuilderState(builder => builder, schema => PatientBuilderFactory.Create(schema).WithId("factory-id")))
            .Build();

        // Assert
        PatientId(context).ShouldBe("factory-id");
    }

    [Fact]
    public void GivenBranchAndFractionalValuesUnderDifferentCultures_WhenBuilt_ThenOutputIsIdentical()
    {
        // Act
        string invariant = BuildBranchScenario(CultureInfo.InvariantCulture);
        string french = BuildBranchScenario(new CultureInfo("fr-FR"));

        // Assert
        french.ShouldBe(invariant);
        french.ShouldContain("Maintain HbA1c < 6.5%");
        french.ShouldContain("Lose 12.5 pounds");
        french.ShouldContain("Take 0.5 tablet");
    }

    [Fact]
    public void GivenCatalogScenarioUnderNonGregorianCulture_WhenInvoked_ThenOutputIsIdentical()
    {
        // Act
        string invariant = InvokeUnder(CultureInfo.InvariantCulture, "DiabeticPatient");
        string thai = InvokeUnder(new CultureInfo("th-TH"), "DiabeticPatient");

        // Assert
        thai.ShouldBe(invariant);
    }

    [Fact]
    public void GivenBirthDateThenClock_WhenReadingAge_ThenAgeFollowsTheClock()
    {
        // Arrange
        var builder = PatientBuilderFactory.Create(Schema, 1).WithBirthDate(2000, 1, 1);

        // Act
        builder.WithClock(Ignixa.FhirFakes.Generation.FakeClock.At(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero)));

        // Assert
        builder.Age.ShouldBe(30);
    }

    [Theory]
    [InlineData(3, 29)]
    [InlineData(12, 30)]
    public void GivenBirthYearThenClock_WhenReadingAge_ThenAgeFollowsTheClockFromJulyFirst(int clockMonth, int expectedAge)
    {
        // Arrange
        var builder = PatientBuilderFactory.Create(Schema, 1).WithBirthYear(2000);

        // Act
        builder.WithClock(Ignixa.FhirFakes.Generation.FakeClock.At(new DateTimeOffset(2030, clockMonth, 1, 0, 0, 0, TimeSpan.Zero)));

        // Assert
        builder.Age.ShouldBe(expectedAge);
    }

    [Theory]
    [InlineData(4, 30, 29)]
    [InlineData(5, 1, 30)]
    public void GivenBirthMonthThenClock_WhenReadingAge_ThenBirthdayCountsFromTheFirstOfTheMonth(int clockMonth, int clockDay, int expectedAge)
    {
        // Arrange
        var builder = PatientBuilderFactory.Create(Schema, 1).WithBirthDate(2000, 5);

        // Act
        builder.WithClock(Ignixa.FhirFakes.Generation.FakeClock.At(new DateTimeOffset(2030, clockMonth, clockDay, 0, 0, 0, TimeSpan.Zero)));

        // Assert
        builder.Age.ShouldBe(expectedAge);
    }

    [Fact]
    public void GivenFlatSegmentContainingSlash_WhenDerivingIds_ThenItDoesNotAliasTheNestedScope()
    {
        // Arrange
        var options = new Ignixa.FhirFakes.Generation.FakeGenerationOptions { Seed = 4 };
        var flat = new Ignixa.FhirFakes.Generation.GenerationEntropy(options);
        var nested = new Ignixa.FhirFakes.Generation.GenerationEntropy(options);

        // Act
        string flatId;
        using (flat.Enter("outer#0/id:child"))
        {
            flatId = flat.NextId("Patient");
        }

        string nestedId;
        using (nested.Enter("outer#0"))
        using (nested.Enter("id:child"))
        {
            nestedId = nested.NextId("Patient");
        }

        // Assert
        flatId.ShouldNotBe(nestedId);
    }

    [Fact]
    public void GivenSegmentContainingKeySeparator_WhenDerivingSeeds_ThenItDoesNotAliasAPurposeContainingTheSeparator()
    {
        // Arrange
        var options = new Ignixa.FhirFakes.Generation.FakeGenerationOptions { Seed = 4 };
        var segmentHolder = new Ignixa.FhirFakes.Generation.GenerationEntropy(options);
        var purposeHolder = new Ignixa.FhirFakes.Generation.GenerationEntropy(options);

        // Act
        int segmentSeed;
        using (segmentHolder.Enter("a\u001Fseed\u001Fp"))
        {
            segmentSeed = segmentHolder.NextSeed("q");
        }

        int purposeSeed;
        using (purposeHolder.Enter("a"))
        {
            purposeSeed = purposeHolder.NextSeed("p\u001Fseed\u001Fq");
        }

        // Assert
        segmentSeed.ShouldNotBe(purposeSeed);
    }

    [Fact]
    public void GivenSegmentsWithoutKeySeparator_WhenDerivingIdsAndSeeds_ThenKeysAreUnchanged()
    {
        // Arrange
        var entropy = new Ignixa.FhirFakes.Generation.GenerationEntropy(new Ignixa.FhirFakes.Generation.FakeGenerationOptions { Seed = 4 });

        // Act
        string id;
        int seed;
        using (entropy.Enter("scenario:a/b\\c"))
        using (entropy.Enter("state#0"))
        {
            id = entropy.NextId("Patient");
            seed = entropy.NextSeed("faker");
        }

        // Assert
        id.ShouldBe("8c86e742-6135-88c3-a3e2-dd03e972f1b1");
        seed.ShouldBe(1539179153);
    }

    [Fact]
    public void GivenTwoCatalogScenariosWithUnnamedBuilders_WhenInvokedWithOneSeed_ThenIdsDiffer()
    {
        // Arrange
        ScenarioCatalog.RegisterAssembly(typeof(GenerationIdentityTests).Assembly);

        // Act
        ScenarioContext first = ScenarioCatalog.Invoke(ScenarioCatalog.Find("UnnamedTestScenarioA")!, Schema);
        ScenarioContext second = ScenarioCatalog.Invoke(ScenarioCatalog.Find("UnnamedTestScenarioB")!, Schema);

        // Assert
        PatientId(first).ShouldNotBe(PatientId(second));
        first.CurrentEncounter!.Id.ShouldNotBe(second.CurrentEncounter!.Id);
    }

    [Fact]
    public void GivenFactoryReturnsUnseededBuilderConstructedOutsideIt_WhenScenarioBuiltTwice_ThenPatientsAreIdentical()
    {
        // Act
        string first = BuildWithFactory(PatientBuilderFactory.Create(Schema));
        string second = BuildWithFactory(PatientBuilderFactory.Create(Schema));

        // Assert
        second.ShouldBe(first);
    }

    [Fact]
    public void GivenFactoryReturnsBuilderSeededOutsideIt_WhenScenarioBuiltTwice_ThenPatientsAreIdentical()
    {
        // Act
        string first = BuildWithFactory(PatientBuilderFactory.Create(Schema).WithSeed(7).FromSeattle());
        string second = BuildWithFactory(PatientBuilderFactory.Create(Schema).WithSeed(7).FromSeattle());

        // Assert
        second.ShouldBe(first);
    }

    [Fact]
    public void GivenConfigureReturnsAnotherBuilder_WhenScenarioBuiltTwice_ThenPatientsAreIdenticalAndUseTheScenarioClock()
    {
        // Arrange
        var clock = new DateTimeOffset(2031, 5, 6, 0, 0, 0, TimeSpan.Zero);

        // Act
        string first = BuildWithReplacingConfigure(clock);
        string second = BuildWithReplacingConfigure(clock);

        // Assert
        second.ShouldBe(first);
        first.ShouldContain("2031-05-06");
    }

    [Fact]
    public void GivenConfigureReturnsReplacementThatSamplesDemographics_WhenScenarioBuiltTwice_ThenPatientsAreIdentical()
    {
        // Act
        string first = BuildWithSamplingReplacement();
        string second = BuildWithSamplingReplacement();

        // Assert
        second.ShouldBe(first);
    }

    [Fact]
    public void GivenRelativesBuiltInsideTheConfigureCallback_WhenScenarioBuiltTwice_ThenEachHasItsOwnReproducibleId()
    {
        // Act
        string[] first = BuildFamily();
        string[] second = BuildFamily();

        // Assert
        first.ShouldBeUnique();
        second.ShouldBe(first);
    }

    [Theory]
    [InlineData(nameof(SimulateLifecycle))]
    [InlineData(nameof(GeneratePopulation))]
    [InlineData(nameof(ExecuteStateInDefaultContext))]
    [InlineData(nameof(ExecuteStateInExplicitContext))]
    public void GivenOneFactoryUnderTwoScenarioIds_WhenInvokedWithOneSeed_ThenNoIdIsShared(string factory)
    {
        // Act
        string[] first = InvokeAs("ScenarioA", factory);
        string[] repeated = InvokeAs("ScenarioA", factory);
        string[] second = InvokeAs("ScenarioB", factory);

        // Assert
        first.ShouldNotBeEmpty();
        repeated.ShouldBe(first);
        second.Intersect(first).ShouldBeEmpty();
    }

    [Fact]
    public void GivenLivesDifferingOnlyInEvents_WhenSimulatedWithOneSeed_ThenTheyShareThePatientId()
    {
        // Act
        string plain = PatientId(new PatientLifecycleGenerator(Schema).WithBirthYear(1980).SimulateUntilAge(3));
        string immunized = PatientId(new PatientLifecycleGenerator(Schema).WithBirthYear(1980).AddImmunizationSchedule().SimulateUntilAge(3));

        // Assert
        immunized.ShouldBe(plain);
    }

    private static string[] InvokeAs(string scenarioId, string factory)
    {
        var scenario = new DiscoveredScenario
        {
            Id = scenarioId,
            Title = scenarioId,
            Parameters = [],
            Method = typeof(GenerationIdentityTests).GetMethod(factory, BindingFlags.NonPublic | BindingFlags.Static)!,
        };
        return [.. ScenarioCatalog.Invoke(scenario, Schema).AllResources.Select(resource => $"{resource.ResourceType}/{resource.Id}")];
    }

    private static ScenarioContext SimulateLifecycle(IFhirSchemaProvider schemaProvider) =>
        new PatientLifecycleGenerator(schemaProvider).WithBirthYear(1980).AddImmunizationSchedule().SimulateUntilAge(2);

    private static ScenarioContext GeneratePopulation(IFhirSchemaProvider schemaProvider) =>
        new PopulationGenerator(schemaProvider).Generate("Texas", 1).Single();

    private static ScenarioContext ExecuteStateInDefaultContext(IFhirSchemaProvider schemaProvider) =>
        ExecuteState(new ScenarioContext(), schemaProvider);

    private static ScenarioContext ExecuteStateInExplicitContext(IFhirSchemaProvider schemaProvider) =>
        ExecuteState(new ScenarioContext(new FakeGenerationOptions { Seed = 9 }), schemaProvider);

    private static ScenarioContext ExecuteState(ScenarioContext context, IFhirSchemaProvider schemaProvider)
    {
        PractitionerState.Internist().Execute(context, new SchemaBasedFhirResourceFaker(schemaProvider, context.Seed, context.Clock));
        return context;
    }

    private static string[] BuildFamily()
    {
        string? mother = null;
        string? father = null;
        ScenarioContext context = new ScenarioBuilder(Schema, 11)
            .AddState(new PatientBuilderState(
                child =>
                {
                    mother = PatientBuilderFactory.Create(Schema).WithGender("female").WithAge(30).Build().Id;
                    father = PatientBuilderFactory.Create(Schema).WithGender("male").WithAge(31).Build().Id;
                    return child.WithAge(1);
                },
                schema => PatientBuilderFactory.Create(schema)))
            .Build();
        return [PatientId(context), mother!, father!];
    }

    private static string BuildWithSamplingReplacement()
    {
        ScenarioContext context = new ScenarioBuilder(Schema, 11)
            .AddState(new PatientBuilderState(
                _ => PatientBuilderFactory.Create(Schema).FromSeattle().WithName(),
                schema => PatientBuilderFactory.Create(schema)))
            .Build();
        return context.Patient!.SerializeToString();
    }

    private static string BuildWithFactory(PatientBuilder outside)
    {
        ScenarioContext context = new ScenarioBuilder(Schema, 11)
            .AddState(new PatientBuilderState(patient => patient, _ => outside))
            .Build();
        return context.Patient!.SerializeToString();
    }

    private static string BuildWithReplacingConfigure(DateTimeOffset clock)
    {
        ScenarioContext context = new ScenarioBuilder(Schema, new FakeGenerationOptions { Seed = 11, Clock = FakeClock.At(clock) })
            .AddState(new PatientBuilderState(_ => PatientBuilderFactory.Create(Schema), schema => PatientBuilderFactory.Create(schema)))
            .Build();
        return context.Patient!.SerializeToString();
    }

    private static string InvokeUnder(CultureInfo culture, string scenario)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            ScenarioContext context = ScenarioCatalog.Invoke(ScenarioCatalog.Find(scenario)!, Schema);
            return string.Join("\n", context.AllResources.Select(resource => resource.SerializeToString()));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    private static string BuildBranchScenario(CultureInfo culture)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            ScenarioContext context = new ScenarioBuilder(Schema, 11)
                .WithPatient(age: 40)
                .AddProbabilisticBranch(
                    0.25,
                    new ConditionOnsetState { Code = FhirCode.Conditions.Asthma },
                    new ConditionOnsetState { Code = FhirCode.Conditions.HypertensionEssential })
                .AddGlucoseControlGoal(6.5m)
                .AddWeightLossGoal(12.5m)
                .AddMedicationOrder(new MedicationOrderState { Code = FhirCode.Medications.Lisinopril10mg, DoseQuantity = 0.5m })
                .Build();
            return string.Join("\n", context.AllResources.Select(resource => resource.SerializeToString()));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    private static string PatientId(ScenarioContext context) => context.Patient!.MutableNode()["id"]!.GetValue<string>();
}
