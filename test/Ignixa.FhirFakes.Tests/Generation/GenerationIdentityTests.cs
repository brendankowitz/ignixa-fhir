// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirFakes.Lifecycle;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.Serialization.TestSupport;
using Ignixa.Specification.Generated;
using Shouldly;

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

    private static string PatientId(ScenarioContext context) => context.Patient!.MutableNode()["id"]!.GetValue<string>();
}
