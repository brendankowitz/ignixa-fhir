// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Population;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Workflow;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Serialization.TestSupport;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Generation;

/// <summary>
/// Reproducibility and clock propagation hold for every supported FHIR version, not only R4.
/// </summary>
public class CrossVersionReproducibilityTests
{
    private static readonly DateTimeOffset Instant = new(2032, 4, 5, 6, 7, 8, TimeSpan.Zero);

    private static readonly FakeGenerationOptions Options = new() { Seed = 23, Clock = FakeClock.At(Instant) };

    private static string InstantText => Instant.UtcDateTime.ToString("o");

    [Theory]
    [InlineData("STU3")]
    [InlineData("R4")]
    [InlineData("R4B")]
    [InlineData("R5")]
    public void GivenFhirVersion_WhenInvokingCatalogScenarioTwice_ThenOutputIsIdenticalAndFollowsTheClock(string version)
    {
        // Arrange
        var schema = SchemaFor(version);
        var scenario = ScenarioCatalog.Find("DiabeticPatient")!;

        // Act
        var first = ScenarioCatalog.Invoke(scenario, schema, Options).AllResources;
        var second = ScenarioCatalog.Invoke(scenario, schema, Options).AllResources;

        // Assert
        first.Count.ShouldBeGreaterThan(1);
        first.ShouldAllBe(resource => LastUpdated(resource) == InstantText);
        Serialize(second).ShouldBe(Serialize(first));
    }

    [Theory]
    [InlineData("STU3")]
    [InlineData("R4")]
    [InlineData("R4B")]
    [InlineData("R5")]
    public void GivenFhirVersion_WhenGeneratingPopulationTwice_ThenOutputIsIdenticalAndFollowsTheClock(string version)
    {
        // Arrange
        var generator = new PopulationGenerator(SchemaFor(version));

        // Act
        var first = generator.Generate("Texas", 1, Options).Single().AllResources;
        var second = generator.Generate("Texas", 1, Options).Single().AllResources;

        // Assert
        first.Count.ShouldBeGreaterThan(1);
        first.ShouldAllBe(resource => LastUpdated(resource) == InstantText);
        Serialize(second).ShouldBe(Serialize(first));
    }

    [Theory]
    [InlineData("STU3")]
    [InlineData("R4")]
    [InlineData("R4B")]
    [InlineData("R5")]
    public void GivenFhirVersion_WhenInvokingWorkflowScenarioTwice_ThenOutputIsIdenticalAndFollowsTheClock(string version)
    {
        // Arrange
        var schema = SchemaFor(version);
        var scenario = WorkflowScenarioCatalog.Find("DailyAppointmentSchedule")!;
        var options = new WorkflowScenarioOptions { Seed = Options.Seed, Clock = Options.Clock };

        // Act
        var first = WorkflowScenarioCatalog.Invoke(scenario, schema, options).Graph.AllResources;
        var second = WorkflowScenarioCatalog.Invoke(scenario, schema, options).Graph.AllResources;

        // Assert
        first.Count.ShouldBeGreaterThan(1);
        first.ShouldAllBe(resource => LastUpdated(resource) == InstantText);
        Serialize(second).ShouldBe(Serialize(first));
    }

    private static IFhirSchemaProvider SchemaFor(string version) => version switch
    {
        "STU3" => new STU3CoreSchemaProvider(),
        "R4" => new R4CoreSchemaProvider(),
        "R4B" => new R4BCoreSchemaProvider(),
        "R5" => new R5CoreSchemaProvider(),
        _ => throw new ArgumentOutOfRangeException(nameof(version), version, "Unsupported FHIR version."),
    };

    private static string LastUpdated(ResourceJsonNode resource) =>
        resource.MutableNode()["meta"]!["lastUpdated"]!.GetValue<string>();

    private static string Serialize(IEnumerable<ResourceJsonNode> resources) =>
        string.Join("\n", resources.Select(resource => resource.SerializeToString()));
}