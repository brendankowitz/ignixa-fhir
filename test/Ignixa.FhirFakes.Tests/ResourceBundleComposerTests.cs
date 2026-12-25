// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.Predefined;
using Ignixa.FhirFakes.Workflow;
using Ignixa.Models;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Serialization.TestSupport;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Tests;

public class ResourceBundleComposerTests
{
    [Fact]
    public void GivenSameIdsWithDifferentContent_WhenComposingTransactionBundles_ThenBundleIdsDiffer()
    {
        // Arrange
        var first = ResourceJsonNode.Parse("""{"resourceType":"Patient","id":"abc","gender":"male"}""");
        var second = ResourceJsonNode.Parse("""{"resourceType":"Patient","id":"abc","gender":"female"}""");

        // Act
        var firstBundle = ResourceBundleComposer.ToTransactionBundle([first]);
        var secondBundle = ResourceBundleComposer.ToTransactionBundle([second]);

        // Assert
        secondBundle.Id.ShouldNotBe(firstBundle.Id);
    }

    [Fact]
    public void GivenIdenticalContent_WhenComposingTransactionBundles_ThenBundleIdsMatch()
    {
        // Act
        var first = ResourceBundleComposer.ToTransactionBundle([ResourceJsonNode.Parse("""{"resourceType":"Patient","id":"abc"}""")]);
        var second = ResourceBundleComposer.ToTransactionBundle([ResourceJsonNode.Parse("""{"resourceType":"Patient","id":"abc"}""")]);

        // Assert
        second.Id.ShouldBe(first.Id);
    }

    [Fact]
    public void GivenNullElementInSequence_WhenComposingTransactionBundle_ThenThrowsArgumentException()
    {
        var valid = ResourceJsonNode.Parse("""{"resourceType":"Patient","id":"abc"}""");
        ResourceJsonNode[] resources = [valid, null!];

        var exception = Should.Throw<ArgumentException>(() => ResourceBundleComposer.ToTransactionBundle(resources));
        exception.Message.ShouldContain("index 1");
    }

    [Fact]
    public void GivenNullElementInSequence_WhenComposingBatchBundle_ThenThrowsArgumentException()
    {
        var valid = ResourceJsonNode.Parse("""{"resourceType":"Patient","id":"abc"}""");
        ResourceJsonNode[] resources = [valid, null!];

        var exception = Should.Throw<ArgumentException>(() => ResourceBundleComposer.ToBatchBundle(resources));
        exception.Message.ShouldContain("index 1");
    }

    [Fact]
    public void GivenResourceWithMissingId_WhenComposingTransactionBundle_ThenThrowsArgumentExceptionIdentifyingResourceType()
    {
        var resource = ResourceJsonNode.Parse("""{"resourceType":"Patient"}""");

        var exception = Should.Throw<ArgumentException>(() => ResourceBundleComposer.ToTransactionBundle([resource]));
        exception.Message.ShouldContain("Patient");
        exception.Message.ShouldContain("no id");
    }

    [Fact]
    public void GivenResourceWithMissingResourceType_WhenComposingTransactionBundle_ThenThrowsArgumentException()
    {
        var resource = ResourceJsonNode.Parse("""{"id":"abc"}""");

        var exception = Should.Throw<ArgumentException>(() => ResourceBundleComposer.ToTransactionBundle([resource]));
        exception.Message.ShouldContain("no resourceType");
    }

    [Fact]
    public void GivenResourceWithMissingId_WhenComposingBatchBundle_ThenThrowsArgumentException()
    {
        var resource = ResourceJsonNode.Parse("""{"resourceType":"Encounter"}""");

        var exception = Should.Throw<ArgumentException>(() => ResourceBundleComposer.ToBatchBundle([resource]));
        exception.Message.ShouldContain("Encounter");
        exception.Message.ShouldContain("no id");
    }

    [Theory]
    [InlineData("transaction")]
    [InlineData("batch")]
    public void GivenDifferentResourcesWithOneIdentity_WhenComposing_ThenThrowsNamingTheIdentityAndBothIndexes(string bundleType)
    {
        // Arrange
        ResourceJsonNode[] resources =
        [
            ResourceJsonNode.Parse("""{"resourceType":"Patient","id":"abc","gender":"male"}"""),
            ResourceJsonNode.Parse("""{"resourceType":"Encounter","id":"visit"}"""),
            ResourceJsonNode.Parse("""{"resourceType":"Patient","id":"abc","gender":"female"}"""),
        ];

        // Act
        var exception = Should.Throw<ArgumentException>(() => Compose(bundleType, resources));

        // Assert
        exception.ParamName.ShouldBe("resources");
        exception.Message.ShouldContain("Patient/abc");
        exception.Message.ShouldContain("index 0");
        exception.Message.ShouldContain("index 2");
        exception.Message.ShouldContain("seed");
    }

    [Theory]
    [InlineData("transaction")]
    [InlineData("batch")]
    public void GivenOneResourceTwice_WhenComposing_ThenItHasOneEntry(string bundleType)
    {
        // Arrange
        ResourceJsonNode[] resources =
        [
            ResourceJsonNode.Parse("""{"resourceType":"Organization","id":"shared","name":"Clinic"}"""),
            ResourceJsonNode.Parse("""{"resourceType":"Patient","id":"abc"}"""),
            ResourceJsonNode.Parse("""{"resourceType":"Organization","id":"shared","name":"Clinic"}"""),
        ];

        // Act
        JsonArray entries = Compose(bundleType, resources).MutableNode()["entry"]!.AsArray();

        // Assert
        entries.Select(entry => entry!["resource"]!["resourceType"]!.GetValue<string>()).ShouldBe(["Organization", "Patient"]);
    }

    [Fact]
    public void GivenDifferentResourceTypesWithOneId_WhenComposingBatchBundle_ThenBothAreKept()
    {
        // Arrange
        ResourceJsonNode[] resources =
        [
            ResourceJsonNode.Parse("""{"resourceType":"Patient","id":"abc"}"""),
            ResourceJsonNode.Parse("""{"resourceType":"Encounter","id":"abc"}"""),
        ];

        // Act
        JsonArray entries = ResourceBundleComposer.ToBatchBundle(resources).MutableNode()["entry"]!.AsArray();

        // Assert
        entries.Count.ShouldBe(2);
    }

    [Fact]
    public void GivenGraphOfOnePredefinedScenarioWithDifferentArguments_WhenComposing_ThenDistinctSeedsAreRequired()
    {
        // Arrange
        var schema = new R4CoreSchemaProvider();
        var colliding = new ResourceGraph();
        colliding.AddScenario(schema.GetDiabeticPatient(age: 52));
        colliding.AddScenario(schema.GetDiabeticPatient(age: 71, severity: 4));

        DiscoveredScenario scenario = ScenarioCatalog.Find("DiabeticPatient")!;
        var seeded = new ResourceGraph();
        seeded.AddScenario(ScenarioCatalog.Invoke(scenario, schema, new FakeGenerationOptions { Seed = 1 }, new Dictionary<string, object?> { ["age"] = 52 }));
        seeded.AddScenario(ScenarioCatalog.Invoke(scenario, schema, new FakeGenerationOptions { Seed = 2 }, new Dictionary<string, object?> { ["age"] = 71, ["severity"] = 4 }));

        // Act
        var exception = Should.Throw<ArgumentException>(() => ResourceBundleComposer.ToTransactionBundle(colliding.AllResources));
        JsonArray entries = ResourceBundleComposer.ToTransactionBundle(seeded.AllResources).MutableNode()["entry"]!.AsArray();

        // Assert
        exception.Message.ShouldContain("Patient/");
        entries.Count.ShouldBe(seeded.AllResources.Count);
        entries.Select(entry => entry!["fullUrl"]!.GetValue<string>()).ShouldBeUnique();
    }

    private static Bundle Compose(string bundleType, IEnumerable<ResourceJsonNode> resources) =>
        bundleType == "batch" ? ResourceBundleComposer.ToBatchBundle(resources) : ResourceBundleComposer.ToTransactionBundle(resources);

    [Fact]
    public void GivenValidResources_WhenComposingTransactionBundle_ThenSucceeds()
    {
        var resource = ResourceJsonNode.Parse("""{"resourceType":"Patient","id":"abc"}""");

        var bundle = ResourceBundleComposer.ToTransactionBundle([resource]);

        bundle.MutableNode()["type"]?.GetValue<string>().ShouldBe("transaction");
    }
}
