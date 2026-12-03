// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.Codes;
using Ignixa.FhirFakes.Scenarios.States;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Serialization.TestSupport;
using Ignixa.Specification.Generated;
using Shouldly;
using FhirCode = Ignixa.FhirFakes.Scenarios.Codes.FhirCode;

namespace Ignixa.FhirFakes.Tests.Generation;

/// <summary>
/// A state's ids and random values come from sub-streams keyed by its own identity, so editing one state leaves the
/// output of every other state unchanged.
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

        // Assert
        var keys = context.AllResources.Select(r => $"{r.ResourceType}/{r.Id}").ToList();
        keys.Count.ShouldBeGreaterThan(4);
        keys.Distinct().Count().ShouldBe(keys.Count);
    }

    [Fact]
    public void GivenStateValuesChanged_WhenBuilding_ThenOnlyThatStatesResourceChanges()
    {
        // Act
        var original = BuildWithGlucoseRange(80m, 140m);
        var edited = BuildWithGlucoseRange(150m, 250m);

        // Assert
        var changed = original.AllResources
            .Zip(edited.AllResources)
            .Where(pair => Json(pair.First) != Json(pair.Second))
            .Select(pair => pair.First.ResourceType)
            .ToList();
        changed.ShouldBe(["Observation"]);
    }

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
