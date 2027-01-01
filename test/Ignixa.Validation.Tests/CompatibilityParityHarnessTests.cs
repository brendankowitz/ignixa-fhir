// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License. See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Validation.Abstractions;
using Ignixa.Validation.Schema;
using Ignixa.Validation.Tests.TestHelpers;
using Shouldly;

namespace Ignixa.Validation.Tests;

/// <summary>
/// Differential parity baseline for the <c>$import</c> validation pass: <see cref="ValidationDepth.Compatibility"/> with
/// terminology skipped, over an element derived from <see cref="ResourceJsonNode"/>. Hosts reject a resource on its first
/// non-root-<c>id</c> error, so the issue order is part of the contract, not only the issue set. Any optimization of this
/// pass must reproduce <c>TestData/CompatibilityParity/baseline.json</c> exactly.
/// </summary>
public class CompatibilityParityHarnessTests
{
    private const int NestedContainedLevels = ValidationState.MaxNestingDepth + 8;

    private static readonly ISchema Schema = TestSchemaProvider.GetR4Schema();

    private static readonly IValidationSchemaResolver Resolver =
        new CachedValidationSchemaResolver(new StructureDefinitionSchemaResolver(Schema));

    private static readonly Dictionary<string, string> Cases = new(StringComparer.Ordinal)
    {
        ["valid-patient"] = """
            {"resourceType":"Patient","id":"p1","active":true,"name":[{"family":"Doe","given":["Jane"]}],"gender":"female","birthDate":"1990-01-15"}
            """,
        ["valid-observation-choice"] = """
            {"resourceType":"Observation","id":"o1","status":"final","code":{"coding":[{"system":"http://loinc.org","code":"8480-6"}]},"subject":{"reference":"Patient/p1"},"effectiveDateTime":"2024-10-20T10:30:00Z","valueQuantity":{"value":120,"unit":"mmHg","system":"http://unitsofmeasure.org","code":"mm[Hg]"}}
            """,
        ["unknown-property"] = """
            {"resourceType":"Patient","id":"p1","favouriteColour":"blue","name":[{"family":"Doe","nickname":"JD"}]}
            """,
        ["wrong-json-type"] = """
            {"resourceType":"Patient","id":"p1","active":"yes","birthDate":19900115,"name":{"family":"Doe"},"gender":["female"]}
            """,
        ["invalid-primitive-format"] = """
            {"resourceType":"Patient","id":"p1","birthDate":"15/01/1990","gender":"woman","multipleBirthInteger":1.5}
            """,
        ["empty-array"] = """
            {"resourceType":"Patient","id":"p1","name":[],"identifier":[{"system":"http://example.org","value":"1"}],"telecom":[]}
            """,
        ["valid-primitive-shadow-extension"] = """
            {"resourceType":"Patient","id":"p1","_birthDate":{"extension":[{"url":"http://hl7.org/fhir/StructureDefinition/data-absent-reason","valueCode":"unknown"}]}}
            """,
        ["primitive-shadow-extension"] = """
            {"resourceType":"Patient","id":"p1","birthDate":"1990-01-15","_birthDate":{"extension":[{"valueCode":"unknown"}],"unexpected":true},"_gender":"female"}
            """,
        ["choice-element-conflicts"] = """
            {"resourceType":"Observation","id":"o1","status":"final","code":{"text":"bp"},"valueString":"high","valueQuantity":{"value":120},"valueWidget":"x","effectiveDateTime":"not-a-date"}
            """,
        ["nested-complex-type"] = """
            {"resourceType":"Patient","id":"p1","contact":[{"name":{"family":"Doe","prefix":"Dr"},"telecom":[{"system":"pager-ish","value":"1"}],"period":{"start":"yesterday"},"organization":{"reference":42}}],"identifier":[{"period":{"end":"2020-13-01"},"assigner":{"display":"Org","bogus":1}}]}
            """,
        ["contained-resource"] = """
            {"resourceType":"Patient","id":"p1","contained":[{"resourceType":"Practitioner","id":"pr1","gender":"robot","unknownField":1},{"resourceType":"NotAResource","id":"x"}],"generalPractitioner":[{"reference":"#pr1"}]}
            """,
        ["bundle-entry"] = """
            {"resourceType":"Bundle","id":"b1","type":"collection","entry":[{"fullUrl":"urn:uuid:7f8e7a3c-2b1d-4f0e-9c1a-0d2e3f4a5b6c","resource":{"resourceType":"Patient","id":"p1","active":"nope"}},{"resource":{"resourceType":"Observation","id":"o1","status":"invented","code":{"text":"x"}}},{"fullUrl":"urn:uuid:1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d","request":{"method":"POST","url":"Patient"}}]}
            """,
        ["valueset-conformance"] = """
            {"resourceType":"ValueSet","id":"vs1","status":"active","compose":{"include":[{"system":"not-an-absolute-uri"},{"system":"http://example.org/cs","valueSet":["http://example.org/vs"],"concept":[{"code":"a"}]}]}}
            """,
        ["codesystem-conformance"] = """
            {"resourceType":"CodeSystem","id":"cs1","status":"active","content":"complete","supplements":"http://example.org/CodeSystem/base","concept":[{"code":"a"},{"code":"a"}]}
            """,
        ["root-id-error-before-other-errors"] = """
            {"resourceType":"Patient","id":"bad id!","active":"yes","unknownBeforeName":1,"name":[{"family":"Doe"}]}
            """,
        ["root-id-error-only"] = """
            {"resourceType":"Patient","id":"this-id-is-far-too-long-to-be-a-valid-fhir-id-because-it-exceeds-sixty-four-characters"}
            """,
    };

    private static readonly JsonSerializerOptions BaselineFormat = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly Lazy<Dictionary<string, string[][]>> Baseline = new(LoadBaseline);

    public static TheoryData<string> CaseNames => new(Cases.Keys);

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void GivenParityCase_WhenValidatingThroughTheImportPath_ThenIssuesMatchTheBaselineInOrder(string caseName)
    {
        // Arrange
        var expected = Baseline.Value[caseName];

        // Act
        var actual = Snapshot(ValidateThroughImportPath(Cases[caseName]));

        // Assert
        ToJson(actual).ShouldBe(ToJson(expected), $"Paste this into baseline.json for '{caseName}' only if the change is intended.");
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void GivenParityCase_WhenValidatedRepeatedlyFromFreshParses_ThenTheIssueSequenceIsIdentical(string caseName)
    {
        // Arrange
        var json = Cases[caseName];
        var first = Snapshot(ValidateThroughImportPath(json));

        // Act
        var repeats = Enumerable.Range(0, 5).Select(_ => Snapshot(ValidateThroughImportPath(json))).ToList();

        // Assert
        repeats.ShouldAllBe(repeat => ToJson(repeat) == ToJson(first));
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void GivenParityCase_WhenTheSameElementIsValidatedTwice_ThenTheSecondPassMatchesTheFirst(string caseName)
    {
        // Arrange
        var resource = JsonSourceNodeFactory.Parse(Cases[caseName]);
        var element = resource.ToElement(Schema);
        var schema = SchemaFor(element);

        // Act
        var first = Snapshot(schema.Validate(element, ImportSettings()));
        var second = Snapshot(schema.Validate(element, ImportSettings()));

        // Assert
        ToJson(second).ShouldBe(ToJson(first));
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void GivenParityCase_WhenValidatedFromAMaterializedJsonNode_ThenIssuesMatchTheImportPath(string caseName)
    {
        // Arrange
        var json = Cases[caseName];
        var importIssues = Snapshot(ValidateThroughImportPath(json));
        var element = JsonNodeSourceNode.Create(JsonNode.Parse(json)!).ToElement(Schema);

        // Act
        var materializedIssues = Snapshot(SchemaFor(element).Validate(element, ImportSettings()));

        // Assert
        ToJson(materializedIssues).ShouldBe(ToJson(importIssues));
    }

    [Fact]
    public void GivenTheBaselineFile_WhenComparedToTheCaseTable_ThenEveryCaseHasExactlyOneBaselineEntry()
    {
        Baseline.Value.Keys.Order(StringComparer.Ordinal).ShouldBe(Cases.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void GivenTheBaseline_WhenPartitionedByCaseName_ThenOnlyValidCasesAreIssueFreeAndEveryOtherCaseCarriesAnError()
    {
        foreach (var (name, issues) in Baseline.Value)
        {
            if (name.StartsWith("valid-", StringComparison.Ordinal))
            {
                issues.ShouldBeEmpty(name);
            }
            else
            {
                issues.ShouldContain(issue => issue[0] == nameof(IssueSeverity.Error), name);
            }
        }
    }

    /// <summary>
    /// <c>$import</c> parses with System.Text.Json's default depth of 64, which rejects this document before validation runs,
    /// so the validator's own nesting guard is only reachable from a <see cref="JsonNode"/> parsed with a raised ceiling.
    /// </summary>
    [Fact]
    public void GivenContainedResourcesNestedPastTheLimit_WhenValidatingAtCompatibility_ThenIssuesMatchTheBaselineInOrder()
    {
        // Arrange
        var json = NestedContainedPatients(NestedContainedLevels);
        var node = JsonNode.Parse(json, nodeOptions: null, documentOptions: new JsonDocumentOptions { MaxDepth = 512 })!;
        var element = JsonNodeSourceNode.Create(node).ToElement(Schema);

        // Act
        var first = Snapshot(SchemaFor(element).Validate(element, ImportSettings()));
        var second = Snapshot(SchemaFor(element).Validate(element, ImportSettings()));

        // Assert
        Should.Throw<JsonException>(() => JsonSourceNodeFactory.Parse(json));
        string[][] expected =
        [
            [nameof(IssueSeverity.Warning), "validation-nesting-limit", NestedContainedLocation(ValidationState.MaxNestingDepth + 1), "'contained' was not validated: nesting depth limit of 64 reached"],
        ];
        ToJson(first).ShouldBe(ToJson(expected));
        ToJson(second).ShouldBe(ToJson(first));
    }

    private static ValidationSettings ImportSettings() => new()
    {
        Depth = ValidationDepth.Compatibility,
        SkipTerminologyValidation = true,
    };

    private static ValidationResult ValidateThroughImportPath(string json)
    {
        var element = JsonSourceNodeFactory.Parse(json).ToElement(Schema);
        return SchemaFor(element).Validate(element, ImportSettings());
    }

    private static ValidationSchema SchemaFor(IElement element) =>
        Resolver.GetSchema($"http://hl7.org/fhir/StructureDefinition/{element.InstanceType}")
            ?? throw new InvalidOperationException($"No R4 schema for '{element.InstanceType}'.");

    private static string[][] Snapshot(ValidationResult result) =>
        [.. result.Issues.Select(issue => new[] { issue.Severity.ToString(), issue.Code, issue.Path, issue.Message })];

    private static string ToJson(IEnumerable<string[]> issues) =>
        string.Join('\n', issues.Select(issue => JsonSerializer.Serialize(issue, BaselineFormat)));

    private static Dictionary<string, string[][]> LoadBaseline()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "CompatibilityParity", "baseline.json");
        return JsonSerializer.Deserialize<Dictionary<string, string[][]>>(File.ReadAllText(path))
            ?? throw new InvalidOperationException($"Empty parity baseline at '{path}'.");
    }

    private static string NestedContainedPatients(int levels)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < levels; i++)
        {
            sb.Append($$"""{"resourceType":"Patient","id":"p{{i}}","contained":[""");
        }

        sb.Append("""{"resourceType":"Patient","id":"leaf"}""");
        for (var i = 0; i < levels; i++)
        {
            sb.Append("]}");
        }

        return sb.ToString();
    }

    private static string NestedContainedLocation(int containedLevels) =>
        "Patient" + string.Concat(Enumerable.Repeat(".contained[0]", containedLevels)) + ".contained";
}
