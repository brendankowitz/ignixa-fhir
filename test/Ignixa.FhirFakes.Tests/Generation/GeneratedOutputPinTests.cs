// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.Determinism;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Lifecycle;
using Ignixa.FhirFakes.Population;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Workflow;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Serialization.TestSupport;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Generation;

/// <summary>
/// Pins one output of each graph generator as a literal hash, so output that repeats within a process but differs between
/// processes, runtimes or machines fails here. A pin also changes when generated content changes on purpose, or with a
/// Bogus upgrade; then replace it with the value in the failure, which must be the same on every target framework.
/// </summary>
public class GeneratedOutputPinTests
{
    private static readonly IFhirSchemaProvider Schema = new R4CoreSchemaProvider();

    [Fact]
    public void GivenCatalogScenario_WhenInvoked_ThenOutputMatchesThePin() =>
        Hash(ScenarioCatalog.Invoke(ScenarioCatalog.Find("DiabeticPatient")!, Schema, new FakeGenerationOptions { Seed = 42 }).AllResources)
            .ShouldBe("30b677bd06301efe");

    [Fact]
    public void GivenPopulationPatient_WhenGenerated_ThenOutputMatchesThePin() =>
        Hash(new PopulationGenerator(Schema).Generate("Texas", 1, seed: 42).Single().AllResources)
            .ShouldBe("8fd8e4ceec2a37b5");

    [Fact]
    public void GivenLifecycle_WhenSimulated_ThenOutputMatchesThePin() =>
        Hash(new PatientLifecycleGenerator(Schema)
                .WithSeed(42)
                .WithBirthYear(1980)
                .WithGender("female")
                .AddWellnessSchedule(pediatric: true, adult: true)
                .AddImmunizationSchedule()
                .SimulateUntilAge(20)
                .AllResources)
            .ShouldBe("88fac5c9094aab69");

    [Fact]
    public void GivenWorkflow_WhenInvoked_ThenOutputMatchesThePin() =>
        Hash(WorkflowScenarioCatalog.Invoke(WorkflowScenarioCatalog.Find("DailyAppointmentSchedule")!, Schema, new WorkflowScenarioOptions { Seed = 42 }).Graph.AllResources)
            .ShouldBe("45bbafef909eb9b0");

    private static string Hash(IEnumerable<ResourceJsonNode> resources) =>
        StableHash.Hash64(string.Join('\n', resources.Select(resource => resource.MutableNode().ToJsonString())), 0)
            .ToString("x16", CultureInfo.InvariantCulture);
}
