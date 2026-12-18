// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Collections.Concurrent;
using Ignixa.Abstractions;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification;
using Ignixa.Specification.Extensions;
using Shouldly;
using Xunit;

namespace Ignixa.Serialization.Tests.SourceNodes;

public class SchemaAwareElementChildrenTests
{
    private readonly IFhirSchemaProvider _r4Provider = FhirVersion.R4.GetSchemaProvider();

    [Fact]
    public void GivenManyDistinctAbsentPropertyNames_WhenChildrenQueriedRepeatedly_ThenReturnsEmptyAndPreservesPresentHits()
    {
        const string json = """
            {
              "resourceType": "Observation",
              "id": "obs-misses",
              "status": "final",
              "code": { "coding": [{ "system": "http://loinc.org", "code": "29463-7" }] }
            }
            """;

        IElement element = ResourceJsonNode.Parse(json).ToElement(_r4Provider);
        string[] absentNames =
        [
            "basedOn", "partOf", "category", "focus", "encounter", "issued", "performer",
            "dataAbsentReason", "interpretation", "note", "bodySite", "method", "specimen",
            "device", "referenceRange", "hasMember", "derivedFrom", "component", "contained",
            "extension", "modifierExtension", "value", "effective", "nonExistentOne", "nonExistentTwo",
        ];

        IReadOnlyList<IElement> firstStatus = element.Children("status");
        for (int round = 0; round < 3; round++)
        {
            foreach (string absent in absentNames)
            {
                element.Children(absent).ShouldBeEmpty();
            }
        }

        IReadOnlyList<IElement> secondStatus = element.Children("status");
        secondStatus.ShouldBeSameAs(firstStatus);
        secondStatus.ShouldHaveSingleItem().Value.ShouldBe("final");
        element.Children("code").ShouldHaveSingleItem().InstanceType.ShouldBe("CodeableConcept");
    }

    [Fact]
    public void GivenChoiceElementPresentAndAbsent_WhenChildrenQueriedByBaseName_ThenResolvesChoiceAndHandlesMisses()
    {
        const string withValueJson = """
            {
              "resourceType": "Observation",
              "id": "obs-choice-hit",
              "status": "final",
              "code": { "text": "test" },
              "valueQuantity": { "value": 72, "unit": "bpm" }
            }
            """;

        IElement withValue = ResourceJsonNode.Parse(withValueJson).ToElement(_r4Provider);

        IReadOnlyList<IElement> firstValue = withValue.Children("value");
        firstValue.ShouldHaveSingleItem();
        firstValue[0].Name.ShouldBe("valueQuantity");
        firstValue[0].InstanceType.ShouldBe("Quantity");
        withValue.Children("value").ShouldBeSameAs(firstValue);
        withValue.Children("effective").ShouldBeEmpty();
        withValue.Children("effective").ShouldBeEmpty();
    }

    [Fact]
    public void GivenPrimitiveWithShadowExtensionAndShadowOnlyPrimitive_WhenChildrenQueried_ThenPreservesPrimitiveAndExtensionAccess()
    {
        const string json = """
            {
              "resourceType": "Patient",
              "id": "p-shadow",
              "birthDate": "1990-05-15",
              "_birthDate": {
                "extension": [
                  {
                    "url": "http://example.org/ext/birth-time",
                    "valueString": "morning"
                  }
                ]
              },
              "_gender": {
                "extension": [
                  {
                    "url": "http://example.org/ext/data-absent-reason",
                    "valueCode": "unknown"
                  }
                ]
              }
            }
            """;

        IElement patient = ResourceJsonNode.Parse(json).ToElement(_r4Provider);

        IElement birthDate = patient.Children("birthDate").ShouldHaveSingleItem();
        birthDate.HasPrimitiveValue.ShouldBeTrue();
        birthDate.Value.ShouldNotBeNull();
        birthDate.Children("extension").ShouldHaveSingleItem().Children("value").ShouldHaveSingleItem().Value.ShouldBe("morning");

        IElement gender = patient.Children("gender").ShouldHaveSingleItem();
        gender.HasPrimitiveValue.ShouldBeFalse();
        gender.Value.ShouldBeNull();
        gender.Children("extension").ShouldHaveSingleItem().Children("value").ShouldHaveSingleItem().Value.ShouldBe("unknown");
    }

    [Fact]
    public void GivenNullNameFilter_WhenChildrenQueriedAfterNamedQueries_ThenPreservesSourceOrderAndStableSnapshot()
    {
        const string json = """
            {
              "resourceType": "Observation",
              "id": "obs-order",
              "status": "final",
              "code": { "text": "hr" },
              "valueString": "normal"
            }
            """;

        IElement element = ResourceJsonNode.Parse(json).ToElement(_r4Provider);

        // Interleave misses and named hits before requesting all children.
        element.Children("component").ShouldBeEmpty();
        element.Children("value").ShouldHaveSingleItem().Name.ShouldBe("valueString");
        element.Children("effective").ShouldBeEmpty();

        IReadOnlyList<IElement> allFirst = element.Children(null);
        IReadOnlyList<IElement> allSecond = element.Children(null);

        allSecond.ShouldBeSameAs(allFirst);
        allFirst.Select(c => c.Name).ShouldBe(["id", "status", "code", "valueString"]);
    }

    [Fact]
    public async Task GivenOneSharedElement_WhenQueriedConcurrentlyAcrossThreadsWithHitsAndMisses_ThenAllThreadsObserveConsistentCachedInstances()
    {
        const string json = """
            {
              "resourceType": "Observation",
              "id": "obs-concurrent",
              "status": "final",
              "code": { "coding": [{ "system": "http://loinc.org", "code": "29463-7" }] },
              "valueQuantity": { "value": 80, "unit": "kg" }
            }
            """;

        IElement shared = ResourceJsonNode.Parse(json).ToElement(_r4Provider);
        var statusLists = new ConcurrentBag<IReadOnlyList<IElement>>();
        var valueLists = new ConcurrentBag<IReadOnlyList<IElement>>();
        var allLists = new ConcurrentBag<IReadOnlyList<IElement>>();

        using var startGate = new ManualResetEventSlim(false);
        var tasks = new Task[16];
        for (int t = 0; t < tasks.Length; t++)
        {
            int worker = t;
            tasks[t] = Task.Run(() =>
            {
                startGate.Wait();
                for (int i = 0; i < 20; i++)
                {
                    shared.Children($"absent_{worker}_{i}").ShouldBeEmpty();
                    shared.Children("component").ShouldBeEmpty();
                    shared.Children("effective").ShouldBeEmpty();

                    IReadOnlyList<IElement> status = shared.Children("status");
                    status.ShouldHaveSingleItem().Value.ShouldBe("final");
                    statusLists.Add(status);

                    IReadOnlyList<IElement> value = shared.Children("value");
                    value.ShouldHaveSingleItem().Name.ShouldBe("valueQuantity");
                    valueLists.Add(value);

                    IReadOnlyList<IElement> all = shared.Children(null);
                    all.Select(c => c.Name).ShouldBe(["id", "status", "code", "valueQuantity"]);
                    allLists.Add(all);
                }
            });
        }

        startGate.Set();
        await Task.WhenAll(tasks);

        IReadOnlyList<IElement> expectedStatus = shared.Children("status");
        IReadOnlyList<IElement> expectedValue = shared.Children("value");
        IReadOnlyList<IElement> expectedAll = shared.Children(null);

        statusLists.ShouldAllBe(list => ReferenceEquals(list, expectedStatus));
        valueLists.ShouldAllBe(list => ReferenceEquals(list, expectedValue));
        allLists.ShouldAllBe(list => ReferenceEquals(list, expectedAll));
    }
}
