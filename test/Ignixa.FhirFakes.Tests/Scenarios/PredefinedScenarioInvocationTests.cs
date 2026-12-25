// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Reflection;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Scenarios;

/// <summary>
/// Generation is deterministic, so a scenario that fails for a seed fails for that seed on every call. Every predefined
/// scenario must therefore succeed when called directly with its defaults, and for any seed.
/// </summary>
public class PredefinedScenarioInvocationTests
{
    private const int SeedCount = 20;

    private static readonly IFhirSchemaProvider Schema = new R4CoreSchemaProvider();

    public static TheoryData<string> BuiltInScenarioIds() => new(BuiltInScenarios().Select(scenario => scenario.Id));

    [Theory]
    [MemberData(nameof(BuiltInScenarioIds))]
    public void GivenPredefinedScenarioMethod_WhenCalledDirectlyWithDefaults_ThenItGeneratesAPatient(string id)
    {
        // Arrange
        MethodInfo method = BuiltInScenarios().Single(scenario => scenario.Id == id).Method;
        ParameterInfo[] optional = method.GetParameters()[1..];
        optional.ShouldAllBe(parameter => parameter.HasDefaultValue);

        // Act
        var context = (ScenarioContext)method.Invoke(null, [Schema, .. optional.Select(parameter => parameter.DefaultValue)])!;

        // Assert
        context.Patient.ShouldNotBeNull();
        context.AllResources.Count.ShouldBeGreaterThan(1);
    }

    [Theory]
    [MemberData(nameof(BuiltInScenarioIds))]
    public void GivenCatalogScenario_WhenInvokedWithManySeeds_ThenNoSeedFails(string id)
    {
        // Arrange
        DiscoveredScenario scenario = BuiltInScenarios().Single(scenario => scenario.Id == id);

        // Act
        string[] failures =
        [
            .. Enumerable.Range(0, SeedCount)
                .Select(seed => (Seed: seed, Failure: Record.Exception(() => ScenarioCatalog.Invoke(scenario, Schema, new FakeGenerationOptions { Seed = seed }))))
                .Where(run => run.Failure is not null)
                .Select(run => $"seed {run.Seed}: {run.Failure!.Message}"),
        ];

        // Assert
        failures.ShouldBeEmpty();
    }

    // Other tests register test assemblies with the catalog for the lifetime of the process.
    private static IEnumerable<DiscoveredScenario> BuiltInScenarios() =>
        ScenarioCatalog.GetAll().Where(scenario => scenario.Method.DeclaringType!.Assembly == typeof(ScenarioCatalog).Assembly);
}
