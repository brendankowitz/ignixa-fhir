// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.Serialization;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Tests;

public class SchemaBasedFhirResourceFakerExtensionsTests
{
    [Fact]
    public void GivenCounts_WhenCreatingPatientCompartmentBundle_ThenPatientLeadsPostEntriesThatReferenceIt()
    {
        // Arrange
        var faker = new SchemaBasedFhirResourceFaker(new R4CoreSchemaProvider(), 7);

        // Act
        var bundle = JsonNode.Parse(faker.CreatePatientCompartmentBundle(observationCount: 2, conditionCount: 1, encounterCount: 1).SerializeToString())!;

        // Assert
        bundle["type"]!.GetValue<string>().ShouldBe("transaction");
        var entries = bundle["entry"]!.AsArray();
        entries.Select(e => e!["resource"]!["resourceType"]!.GetValue<string>())
            .ShouldBe(["Patient", "Encounter", "Condition", "Observation", "Observation"]);

        var patientFullUrl = entries[0]!["fullUrl"]!.GetValue<string>();
        patientFullUrl.ShouldBe($"urn:uuid:{entries[0]!["resource"]!["id"]!.GetValue<string>()}");
        foreach (var entry in entries)
        {
            var resource = entry!["resource"]!;
            var resourceType = resource["resourceType"]!.GetValue<string>();
            entry["fullUrl"]!.GetValue<string>().ShouldBe($"urn:uuid:{resource["id"]!.GetValue<string>()}");
            entry["request"]!["method"]!.GetValue<string>().ShouldBe("POST");
            entry["request"]!["url"]!.GetValue<string>().ShouldBe(resourceType);
            if (resourceType != "Patient")
            {
                resource["subject"]!["reference"]!.GetValue<string>().ShouldBe(patientFullUrl);
            }
        }
    }

    [Fact]
    public void GivenSameSeed_WhenCreatingPatientCompartmentBundleTwice_ThenBundlesAreByteIdentical()
    {
        // Act
        var first = new SchemaBasedFhirResourceFaker(new R4CoreSchemaProvider(), 7).CreatePatientCompartmentBundle().SerializeToString();
        var second = new SchemaBasedFhirResourceFaker(new R4CoreSchemaProvider(), 7).CreatePatientCompartmentBundle().SerializeToString();

        // Assert
        second.ShouldBe(first);
    }
}
