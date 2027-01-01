// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Collections;
using System.Collections.Concurrent;
using System.Text.Json.Nodes;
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
    public void GivenManyDistinctAbsentPropertyNames_WhenChildrenQueriedRepeatedly_ThenMissesAreNotCachedAndHitsAre()
    {
        // Arrange
        const string json = """
            {
              "resourceType": "Observation",
              "id": "obs-misses",
              "status": "final",
              "code": { "coding": [{ "system": "http://loinc.org", "code": "29463-7" }] }
            }
            """;

        var source = new ChildrenCallCountingNavigator(JsonNode.Parse(json).AsObject());
        IElement element = source.ToElement(_r4Provider);
        string[] absentNames =
        [
            "basedOn", "partOf", "category", "focus", "encounter", "issued", "performer",
            "dataAbsentReason", "interpretation", "note", "bodySite", "method", "specimen",
            "device", "referenceRange", "hasMember", "derivedFrom", "component", "contained",
            "extension", "modifierExtension", "value", "effective", "nonExistentOne", "nonExistentTwo",
        ];

        // Act
        IReadOnlyList<IElement> firstStatus = element.Children("status");
        for (int round = 0; round < 3; round++)
        {
            foreach (string absent in absentNames)
            {
                element.Children(absent).ShouldBeEmpty();
            }
        }

        IReadOnlyList<IElement> secondStatus = element.Children("status");

        // Assert
        absentNames.ShouldAllBe(absent => source.ChildrenCalls(absent) == 3);
        source.ChildrenCalls("status").ShouldBe(1);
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

    [Fact]
    public void GivenTwoVariantsOfOneChoiceElement_WhenChildrenQueriedByBaseName_ThenBothAreReturnedInSourceOrder()
    {
        // Arrange
        const string json = """
            {
              "resourceType": "Patient",
              "id": "two-variants",
              "deceasedBoolean": true,
              "active": true,
              "deceasedDateTime": "2024-01-02"
            }
            """;
        IElement element = ResourceJsonNode.Parse(json).ToElement(_r4Provider);

        // Act
        IReadOnlyList<IElement> deceased = element.Children("deceased");

        // Assert
        deceased.Select(c => c.Name).ShouldBe(["deceasedBoolean", "deceasedDateTime"]);
        deceased.Select(c => c.InstanceType).ShouldBe(["boolean", "dateTime"]);
    }

    [Fact]
    public void GivenASchemaNamingTheChoiceElementWithItsSuffix_WhenChildrenQueriedByBaseName_ThenResolvesTheChoice()
    {
        // Arrange
        const string json = """
            {
              "resourceType": "Observation",
              "id": "obs-suffixed",
              "status": "final",
              "code": { "text": "hr" },
              "valueString": "normal"
            }
            """;
        IElement element = ResourceJsonNode.Parse(json).ToElement(new SuffixedChoiceSchema(_r4Provider));

        // Act
        IReadOnlyList<IElement> value = element.Children("value");

        // Assert
        value.ShouldHaveSingleItem().Name.ShouldBe("valueString");
    }

    [Fact]
    public void GivenADerivedNavigatorWithoutPrefixFiltering_WhenChildrenQueriedByBaseName_ThenResolvesTheChoice()
    {
        // Arrange
        JsonObject root = JsonNode.Parse("""
            {
              "resourceType": "Observation",
              "id": "obs-exact-only",
              "status": "final",
              "code": { "text": "hr" },
              "valueString": "normal"
            }
            """).AsObject();
        IElement element = new ExactNameNavigator(root).ToElement(_r4Provider);

        // Act
        IReadOnlyList<IElement> value = element.Children("value");

        // Assert
        value.ShouldHaveSingleItem().Name.ShouldBe("valueString");
    }

    [Fact]
    public void GivenAChildListThatReportsAParsingErrorWhenEnumerated_WhenChildrenQueried_ThenTheErrorSurfaces()
    {
        // Arrange
        JsonObject root = JsonNode.Parse("""
            {
              "resourceType": "Observation",
              "status": "final",
              "code": { "text": "hr" }
            }
            """).AsObject();
        IElement element = new EnumerationErrorNavigator(root).ToElement(_r4Provider);

        // Act
        Action act = () => element.Children("status");

        // Assert
        act.ShouldThrow<FormatException>();
    }

    [Fact]
    public void GivenADerivedNavigatorThatHidesAChoiceValue_WhenChildrenQueriedByBaseName_ThenTheValueStaysHidden()
    {
        // Arrange
        JsonObject root = JsonNode.Parse("""
            {
              "resourceType": "Observation",
              "id": "obs-hidden",
              "status": "final",
              "code": { "text": "hr" },
              "valueString": "hidden"
            }
            """).AsObject();
        IElement element = new ChildHidingNavigator(root, "valueString").ToElement(_r4Provider);

        // Act
        IReadOnlyList<IElement> value = element.Children("value");

        // Assert
        value.ShouldBeEmpty();
        element.Children("valueString").ShouldBeEmpty();
        element.Children(null).Select(c => c.Name).ShouldBe(["id", "status", "code"]);
    }

    private sealed class ChildrenCallCountingNavigator(JsonObject root)
        : JsonNodeSourceNode(null, root, "Observation", null, "Observation"), ISourceNavigator
    {
        private readonly Dictionary<string, int> _calls = new(StringComparer.Ordinal);

        public int ChildrenCalls(string name) => _calls.GetValueOrDefault(name);

        IEnumerable<ISourceNavigator> ISourceNavigator.Children(string name)
        {
            if (name is not null)
            {
                _calls[name] = ChildrenCalls(name) + 1;
            }

            return Children(name);
        }
    }

    private sealed class ChildHidingNavigator(JsonObject root, string hiddenName)
        : JsonNodeSourceNode(null, root, "Observation", null, "Observation"), ISourceNavigator
    {
        IEnumerable<ISourceNavigator> ISourceNavigator.Children(string name) =>
            Children(name).Where(child => child.Name != hiddenName);
    }

    private sealed class EnumerationErrorNavigator(JsonObject root)
        : JsonNodeSourceNode(null, root, "Observation", null, "Observation"), ISourceNavigator
    {
        IEnumerable<ISourceNavigator> ISourceNavigator.Children(string name) =>
            new EnumerationErrorList(Children(name).ToList());
    }

    // Reads by index, but reports a parsing error when enumerated, as ISourceNavigator.Children may.
    private sealed class EnumerationErrorList(List<ISourceNavigator> inner) : IReadOnlyList<ISourceNavigator>
    {
        public ISourceNavigator this[int index] => inner[index];

        public int Count => inner.Count;

        public IEnumerator<ISourceNavigator> GetEnumerator() => throw new FormatException("Malformed child.");

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // Matches exact names only and ignores the "*" prefix filter, as Firely's PocoNode does for unmapped elements.
    private sealed class ExactNameNavigator(JsonObject root)
        : JsonNodeSourceNode(null, root, "Observation", null, "Observation"), ISourceNavigator
    {
        IEnumerable<ISourceNavigator> ISourceNavigator.Children(string name) =>
            name is null ? Children() : Children().Where(child => child.Name == name);
    }

    // Package-backed schemas name a choice element "value[x]" rather than "value".
    private sealed class SuffixedChoiceSchema(ISchema inner) : ISchema
    {
        public FhirVersion Version => inner.Version;

        public IType GetTypeDefinition(string typeName) =>
            inner.GetTypeDefinition(typeName) is { } type ? new SuffixedChoiceType(type, type.Info.Name) : null;

        public bool IsKnownType(string typeName) => inner.IsKnownType(typeName);
    }

    private sealed class SuffixedChoiceType(IType inner, string name) : IType
    {
        public TypeInfo Info { get; } = new(name, inner.Info.Primitive, inner.Info.IsResource, inner.Info.IsAbstract, inner.Info.IsChoiceElement, inner.Info.IsModifier);

        public bool IsCollection => inner.IsCollection;

        public bool IsRequired => inner.IsRequired;

        public bool InSummary => inner.InSummary;

        public int Order => inner.Order;

        public IReadOnlyList<IType> Children { get; } =
            [.. inner.Children.Select(child => child.Info.IsChoiceElement ? new SuffixedChoiceType(child, child.Info.Name + "[x]") : child)];
    }
}
