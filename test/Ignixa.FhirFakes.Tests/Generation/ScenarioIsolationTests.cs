// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.Codes;
using Ignixa.FhirFakes.Scenarios.Predefined;
using Ignixa.FhirFakes.Scenarios.States;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Serialization.TestSupport;
using Ignixa.Specification.Generated;
using Shouldly;
using FhirCode = Ignixa.FhirFakes.Scenarios.Codes.FhirCode;

namespace Ignixa.FhirFakes.Tests.Generation;

/// <summary>
/// A state's ids and random values come from sub-streams keyed by its own identity, so inserting or editing a state
/// with a different key leaves the other states' streams unchanged. Siblings sharing a key are numbered by occurrence,
/// so inserting or reordering them changes their values and ids, and shared simulation state (such as CurrentTime) can
/// still change downstream output.
/// </summary>
public class ScenarioIsolationTests
{
    private readonly IFhirSchemaProvider _schemaProvider = new R4CoreSchemaProvider();

    [Fact]
    public void GivenExtraStatesInserted_WhenBuilding_ThenResourcesOfOtherStatesAreUnchanged()
    {
        // Act
        var original = Build(insertExtraState: false);
        var edited = Build(insertExtraState: true);

        // Assert
        edited.AllResources.Count.ShouldBe(original.AllResources.Count + 3);
        var editedById = edited.AllResources.ToDictionary(r => $"{r.ResourceType}/{r.Id}", Json);
        foreach (var resource in original.AllResources)
        {
            editedById.ShouldContainKey($"{resource.ResourceType}/{resource.Id}");
            editedById[$"{resource.ResourceType}/{resource.Id}"].ShouldBe(Json(resource));
        }

        edited.Allergies.Count.ShouldBe(1);
    }

    [Fact]
    public void GivenSameSubScenarioTwice_WhenBuilding_ThenEachExecutionGetsDistinctIds()
    {
        // Act
        var context = new ScenarioBuilder(_schemaProvider, seed: 3)
            .WithPatient(p => p.WithAge(30))
            .AddWellnessVisit()
            .AddSubScenario(CommonScenarios.RecordVitalSigns(), "Vitals")
            .AddSubScenario(CommonScenarios.RecordVitalSigns(), "Vitals")
            .Build();

        // Assert: RecordVitalSigns records five observations per execution
        context.Observations.Count.ShouldBe(10);
        context.Observations.Select(o => o.Id).Distinct().Count().ShouldBe(context.Observations.Count);
        var keys = context.AllResources.Select(r => $"{r.ResourceType}/{r.Id}").ToList();
        keys.Distinct().Count().ShouldBe(keys.Count);
    }

    [Fact]
    public void GivenStateValuesChanged_WhenBuilding_ThenOnlyThatStatesResourceChanges()
    {
        // Act
        var original = BuildWithGlucoseRange(80m, 140m);
        var edited = BuildWithGlucoseRange(150m, 250m);

        // Assert
        edited.AllResources.Count.ShouldBe(original.AllResources.Count);
        var changed = original.AllResources
            .Zip(edited.AllResources)
            .Where(pair => Json(pair.First) != Json(pair.Second))
            .Select(pair => pair.First.ResourceType)
            .ToList();
        changed.ShouldBe(["Observation"]);
    }

    [Fact]
    public void GivenEncounterOfAnotherTypeInsertedBefore_WhenBuilding_ThenExistingEncounterKeepsItsId()
    {
        // Act
        var original = new ScenarioBuilder(_schemaProvider, seed: 5)
            .WithPatient(p => p.WithAge(40))
            .AddWellnessVisit()
            .Build();
        var edited = new ScenarioBuilder(_schemaProvider, seed: 5)
            .WithPatient(p => p.WithAge(40))
            .AddEmergencyVisit()
            .AddWellnessVisit()
            .Build();

        // Assert
        var wellnessCode = FhirCode.EncounterTypes.Wellness.Code;
        var originalWellness = original.Encounters.Single(e => EncounterTypeCode(e) == wellnessCode);
        var editedWellness = edited.Encounters.Single(e => EncounterTypeCode(e) == wellnessCode);
        var emergency = edited.Encounters.Single(e => EncounterTypeCode(e) == FhirCode.EncounterTypes.Emergency.Code);
        editedWellness.Id.ShouldBe(originalWellness.Id);
        emergency.Id.ShouldNotBe(originalWellness.Id);
    }

    [Fact]
    public void GivenCompositeChildOfAnotherCodeInserted_WhenBuilding_ThenSiblingKeepsItsId()
    {
        // Act
        var original = BuildWithComposite(new CompositeState { States = [Onset(FhirCode.Conditions.Hypertension)] });
        var edited = BuildWithComposite(new CompositeState
        {
            States = [Onset(FhirCode.Conditions.Asthma), Onset(FhirCode.Conditions.Hypertension)],
        });

        // Assert
        var hypertension = FhirCode.Conditions.Hypertension.Code;
        edited.Conditions.Single(c => ConditionCode(c) == hypertension).Id
            .ShouldBe(original.Conditions.Single(c => ConditionCode(c) == hypertension).Id);
    }

    [Fact]
    public void GivenGoalOfAnotherCodeInsertedBefore_WhenBuilding_ThenExistingGoalIsUnchanged()
    {
        // Act
        var original = new ScenarioBuilder(_schemaProvider, seed: 17)
            .WithPatient(p => p.WithAge(50))
            .AddGlucoseControlGoal()
            .Build();
        var edited = new ScenarioBuilder(_schemaProvider, seed: 17)
            .WithPatient(p => p.WithAge(50))
            .AddBloodPressureControlGoal()
            .AddGlucoseControlGoal()
            .Build();

        // Assert
        original.Goals.Count.ShouldBe(1);
        edited.Goals.Count.ShouldBe(2);
        Json(edited.Goals[1]).ShouldBe(Json(original.Goals[0]));
        edited.Goals[0].Id.ShouldNotBe(edited.Goals[1].Id);
    }

    [Fact]
    public void GivenPredefinedCarePlanInsertedBefore_WhenBuilding_ThenExistingCarePlanIsUnchanged()
    {
        // Act
        var original = new ScenarioBuilder(_schemaProvider, seed: 19)
            .WithPatient(p => p.WithAge(50))
            .AddDiabetesManagementPlan()
            .Build();
        var edited = new ScenarioBuilder(_schemaProvider, seed: 19)
            .WithPatient(p => p.WithAge(50))
            .AddHypertensionManagementPlan()
            .AddDiabetesManagementPlan()
            .Build();

        // Assert
        original.CarePlans.Count.ShouldBe(1);
        edited.CarePlans.Count.ShouldBe(2);
        Json(edited.CarePlans[1]).ShouldBe(Json(original.CarePlans[0]));
        edited.CarePlans[0].Id.ShouldNotBe(edited.CarePlans[1].Id);
    }

    private ScenarioContext BuildWithComposite(CompositeState composite) =>
        new ScenarioBuilder(_schemaProvider, seed: 13)
            .WithPatient(p => p.WithAge(50))
            .AddWellnessVisit()
            .AddProbabilisticBranch(1.0, composite, new DelayState { Exact = TimeSpan.Zero })
            .Build();

    private static ConditionOnsetState Onset(FhirCode code) => new() { Code = code };

    private static string? EncounterTypeCode(ResourceJsonNode encounter) =>
        encounter.MutableNode()["type"]?[0]?["coding"]?[0]?["code"]?.GetValue<string>();

    private static string? ConditionCode(ResourceJsonNode condition) =>
        condition.MutableNode()["code"]?["coding"]?[0]?["code"]?.GetValue<string>();

    private ScenarioContext Build(bool insertExtraState)
    {
        var builder = new ScenarioBuilder(_schemaProvider, seed: 21)
            .WithPatient(p => p.WithAge(55))
            .AddFamilyPractitioner()
            .AddWellnessVisit();

        // The inserted states share types with the states after them, which must still keep their values
        if (insertExtraState)
        {
            builder
                .AddPeanutAllergy()
                .AddObservation(ObservationState.HemoglobinA1c())
                .AddConditionOnset(FhirCode.Conditions.Asthma);
        }

        return builder
            .AddObservation(ObservationState.BloodGlucose())
            .AddConditionOnset(FhirCode.Conditions.Hypertension)
            .AddMedicationOrder(FhirCode.Medications.Lisinopril10mg)
            .AddSubScenario(CommonScenarios.LipidPanel(), "Lipids")
            .Build();
    }

    private ScenarioContext BuildWithGlucoseRange(decimal min, decimal max) =>
        new ScenarioBuilder(_schemaProvider, seed: 8)
            .WithPatient(p => p.WithAge(45))
            .AddWellnessVisit()
            .AddObservation(FhirCode.Observations.BloodGlucose, min, max, "mg/dL")
            .AddConditionOnset(FhirCode.Conditions.Hypertension)
            .Build();

    private static string Json(ResourceJsonNode resource) => resource.MutableNode().ToJsonString();
}
