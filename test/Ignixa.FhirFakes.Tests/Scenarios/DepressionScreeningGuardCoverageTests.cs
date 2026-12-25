// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.Predefined;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Generated;
using Ignixa.Validation;
using Ignixa.Validation.Abstractions;
using Ignixa.Validation.Schema;
using Shouldly;
using Ignixa.Serialization.TestSupport;

namespace Ignixa.FhirFakes.Tests.Scenarios;

/// <summary>
/// <see cref="MentalHealthTreatmentScenario.DepressionScreeningAndTreatment"/> describes a patient who screens positive
/// (PHQ-9 of 10 or more) and is treated. These tests pin that a direct call always reaches the diagnosis and treatment
/// steps, that their resources are schema-valid, and that the screening covers every positive severity band.
/// </summary>
public class DepressionScreeningGuardCoverageTests
{
    private const string MajorDepressiveDisorderCode = "370143000";
    private const string CognitiveBehavioralTherapyCode = "443728008";
    private const string Phq9Code = "44249-1";

    [Fact]
    public void GivenDepressionScreeningScenario_WhenCalledDirectly_ThenTreatmentResourcesPassSchemaValidation()
    {
        // Arrange
        var schemaProvider = new R4CoreSchemaProvider();

        // Act
        ScenarioContext context = schemaProvider.DepressionScreeningAndTreatment();

        // Assert
        context.Conditions.ShouldContain(condition => Code(condition, "code") == MajorDepressiveDisorderCode);
        context.Medications.ShouldNotBeEmpty();
        context.Procedures.ShouldContain(procedure => Code(procedure, "code") == CognitiveBehavioralTherapyCode);
        context.Encounters.Count.ShouldBeGreaterThanOrEqualTo(3);

        var failures = new List<string>();
        foreach (var resource in context.AllResources)
        {
            var errors = ValidateAndCollectErrors(resource.MutableNode(), schemaProvider);
            failures.AddRange(errors.Select(e => $"{resource.ResourceType}: {e}"));
        }

        failures.ShouldBeEmpty();
    }

    [Fact]
    public void GivenDepressionScreeningScenario_WhenInvokedWithManySeeds_ThenEveryScreeningIsPositiveAndEveryBandOccurs()
    {
        // Arrange
        var schemaProvider = new R4CoreSchemaProvider();
        var scenario = ScenarioCatalog.Find(nameof(MentalHealthTreatmentScenario.DepressionScreeningAndTreatment))!;

        // Act
        ScenarioContext[] contexts =
        [
            .. Enumerable.Range(0, 60).Select(seed => ScenarioCatalog.Invoke(scenario, schemaProvider, new FakeGenerationOptions { Seed = seed })),
        ];

        // Assert
        contexts.Select(ScreeningScore).ShouldAllBe(score => score >= 10);
        contexts.Select(context => context.GetAttribute<string>("phq9_severity")).Distinct()
            .ShouldBe(["moderate", "moderately_severe", "severe"], ignoreOrder: true);
    }

    private static decimal ScreeningScore(ScenarioContext context) =>
        context.Observations.First(observation => Code(observation, "code") == Phq9Code)
            .MutableNode()["valueQuantity"]!["value"]!.GetValue<decimal>();
    private static string? Code(ResourceJsonNode resource, string element) =>
        resource.MutableNode()[element]?["coding"]?[0]?["code"]?.GetValue<string>();

    private static IReadOnlyList<string> ValidateAndCollectErrors(JsonNode resourceNode, IFhirSchemaProvider schemaProvider)
    {
        var sourceNode = JsonNodeSourceNode.Create(resourceNode);
        var resourceType = sourceNode.ResourceType ?? sourceNode.Name;

        var canonicalUrl = $"http://hl7.org/fhir/StructureDefinition/{resourceType}";
        var resolver = new CachedValidationSchemaResolver(new StructureDefinitionSchemaResolver(schemaProvider));
        var schema = resolver.GetSchema(canonicalUrl);
        if (schema is null)
        {
            return [$"no schema found for resource type '{resourceType}'"];
        }

        var settings = new ValidationSettings { Depth = ValidationDepth.Spec };
        var element = sourceNode.ToElement(schemaProvider);
        var validationResult = schema.Validate(element, settings);

        return validationResult.Issues
            .Where(i => i.Severity is IssueSeverity.Error or IssueSeverity.Fatal)
            .Select(i => $"@{i.Path}: {i.Message}")
            .ToList();
    }
}
