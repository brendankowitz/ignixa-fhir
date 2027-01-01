// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Validation.Abstractions;
using Ignixa.Validation.Checks;
using Ignixa.Validation.Schema;
using Ignixa.Validation.Tests.TestHelpers;
using Shouldly;
using Xunit;

namespace Ignixa.Validation.Tests;

/// <summary>
/// Behavior and invariant guards for <see cref="ValidationDepth.Compatibility"/> check partitioning
/// and zero-allocation valid fast paths across validation checks and state.
/// </summary>
public class CompatibilityFastPathTests
{
    private static readonly ISchema Schema = TestSchemaProvider.GetR4Schema();
    private static readonly IValidationSchemaResolver Resolver =
        new CachedValidationSchemaResolver(new StructureDefinitionSchemaResolver(Schema));

    private static readonly ValidationSettings CompatibilitySettings = new() { Depth = ValidationDepth.Compatibility };
    private static readonly ValidationSettings SpecSettings = new() { Depth = ValidationDepth.Spec };
    private static readonly ValidationSettings FullSettings = new() { Depth = ValidationDepth.Full };

    [Fact]
    public void GivenValidPatientWithNestedComplexAndShadowElements_WhenValidatingAtCompatibilityDepth_ThenReturnsSingletonSuccess()
    {
        var element = ParseElement("""
            {
                "resourceType": "Patient",
                "id": "pat-1",
                "active": true,
                "name": [
                    {
                        "use": "official",
                        "family": "Smith",
                        "given": ["Jane", null],
                        "_given": [
                            null,
                            {
                                "extension": [
                                    {
                                        "url": "http://example.org/ext/given-part",
                                        "valueString": "middle"
                                    }
                                ]
                            }
                        ]
                    }
                ],
                "birthDate": "1980-01-15",
                "_birthDate": {
                    "id": "bd-1",
                    "extension": [
                        {
                            "url": "http://example.org/ext/birth-time",
                            "valueDateTime": "1980-01-15T08:30:00Z"
                        }
                    ]
                },
                "address": [
                    {
                        "use": "home",
                        "line": ["123 Main St"],
                        "city": "Boston"
                    }
                ]
            }
            """);
        var schema = GetSchema("Patient");

        var result = schema.Validate(element, CompatibilitySettings);

        result.IsValid.ShouldBeTrue();
        result.Issues.ShouldBeEmpty();
        ReferenceEquals(result, ValidationResult.Success()).ShouldBeTrue();
    }

    [Fact]
    public void GivenValidObservationWithComplexChoiceVariantAndRelativeExtension_WhenValidatingAtCompatibilityDepth_ThenReturnsSingletonSuccess()
    {
        var element = ParseElement("""
            {
                "resourceType": "Observation",
                "id": "obs-1",
                "extension": [
                    {
                        "url": "relative-ext",
                        "valueString": "allowed-in-compatibility"
                    }
                ],
                "status": "final",
                "code": {
                    "text": "Blood pressure"
                },
                "valueQuantity": {
                    "value": 120,
                    "unit": "mmHg",
                    "system": "http://unitsofmeasure.org",
                    "code": "mm[Hg]"
                },
                "component": [
                    {
                        "code": {
                            "text": "Diastolic"
                        },
                        "valueQuantity": {
                            "value": 80,
                            "unit": "mmHg"
                        }
                    }
                ]
            }
            """);
        var schema = GetSchema("Observation");

        var result = schema.Validate(element, CompatibilitySettings);

        result.IsValid.ShouldBeTrue();
        result.Issues.ShouldBeEmpty();
        ReferenceEquals(result, ValidationResult.Success()).ShouldBeTrue();
    }

    [Fact]
    public void GivenValidValueSetAndCodeSystem_WhenValidatingAtCompatibilityDepth_ThenReturnsSingletonSuccess()
    {
        var valueSet = ParseElement("""
            {
                "resourceType": "ValueSet",
                "id": "vs-valid",
                "status": "active",
                "compose": {
                    "include": [
                        {
                            "system": "http://example.org/cs",
                            "filter": [
                                { "property": "inactive", "op": "=", "value": "false" }
                            ]
                        }
                    ]
                }
            }
            """);
        var codeSystem = ParseElement("""
            {
                "resourceType": "CodeSystem",
                "id": "cs-valid",
                "status": "active",
                "content": "complete",
                "property": [
                    { "code": "deprecated", "type": "boolean" }
                ],
                "concept": [
                    {
                        "code": "A",
                        "property": [
                            { "code": "deprecated", "valueBoolean": false }
                        ]
                    }
                ]
            }
            """);

        var vsResult = GetSchema("ValueSet").Validate(valueSet, CompatibilitySettings);
        var csResult = GetSchema("CodeSystem").Validate(codeSystem, CompatibilitySettings);

        ReferenceEquals(vsResult, ValidationResult.Success()).ShouldBeTrue();
        ReferenceEquals(csResult, ValidationResult.Success()).ShouldBeTrue();
    }

    [Fact]
    public void GivenValidElement_WhenInvokingIndividualChecksDirectly_ThenReturnsSingletonSuccess()
    {
        var patient = ParseElement("""
            {
                "resourceType": "Patient",
                "id": "pat-direct",
                "name": [{ "family": "Doe", "given": ["John"] }]
            }
            """);
        var state = ValidationState.ForRoot(patient);

        var presentShapeResult = new StructuralShapeCheck("name", isPrimitive: false, isCollection: true, isBackbone: false, string.Empty)
            .Validate(patient, CompatibilitySettings, state);
        var absentShapeResult = new StructuralShapeCheck("telecom", isPrimitive: false, isCollection: true, isBackbone: false, string.Empty)
            .Validate(patient, CompatibilitySettings, state);
        var emptyArrayResult = new EmptyArrayCheck().Validate(patient, CompatibilitySettings, state);
        var jsonStructureResult = new JsonStructureCheck().Validate(patient, CompatibilitySettings, state);

        var passingNestedSchema = new ValidationSchema("http://example.org/HumanName", "HumanName", [], [], []);
        var nestedCheckResult = new NestedComplexTypeCheck("name", isCollection: true, passingNestedSchema)
            .Validate(patient, CompatibilitySettings, state);

        ReferenceEquals(presentShapeResult, ValidationResult.Success()).ShouldBeTrue();
        ReferenceEquals(absentShapeResult, ValidationResult.Success()).ShouldBeTrue();
        ReferenceEquals(emptyArrayResult, ValidationResult.Success()).ShouldBeTrue();
        ReferenceEquals(jsonStructureResult, ValidationResult.Success()).ShouldBeTrue();
        ReferenceEquals(nestedCheckResult, ValidationResult.Success()).ShouldBeTrue();
    }

    [Fact]
    public void GivenNestedComplexTypeWithWarningOnly_WhenValidating_ThenPreservesWarningAndDoesNotCollapseToSuccess()
    {
        var patient = ParseElement("""
            {
                "resourceType": "Patient",
                "id": "pat-warn",
                "name": [{ "family": "Doe" }],
                "maritalStatus": { "text": "Married" }
            }
            """);
        var warningCheck = new WarningOnlyCheck("nested-warn", "Non-fatal nested warning");
        var warningSchema = new ValidationSchema("http://example.org/Warn", "Warn", [], [warningCheck], []);

        var collectionCheck = new NestedComplexTypeCheck("name", isCollection: true, warningSchema);
        var scalarCheck = new NestedComplexTypeCheck("maritalStatus", isCollection: false, warningSchema);

        var collectionResult = collectionCheck.Validate(patient, CompatibilitySettings, ValidationState.ForRoot(patient));
        var scalarResult = scalarCheck.Validate(patient, CompatibilitySettings, ValidationState.ForRoot(patient));

        collectionResult.IsValid.ShouldBeTrue();
        ReferenceEquals(collectionResult, ValidationResult.Success()).ShouldBeFalse();
        collectionResult.Issues.ShouldHaveSingleItem();
        collectionResult.Issues[0].Code.ShouldBe("nested-warn");
        collectionResult.Issues[0].Severity.ShouldBe(IssueSeverity.Warning);

        scalarResult.IsValid.ShouldBeTrue();
        ReferenceEquals(scalarResult, ValidationResult.Success()).ShouldBeFalse();
        scalarResult.Issues.ShouldHaveSingleItem();
        scalarResult.Issues[0].Code.ShouldBe("nested-warn");
        scalarResult.Issues[0].Severity.ShouldBe(IssueSeverity.Warning);
    }

    [Fact]
    public void GivenChoiceVariantWithWarningOnly_WhenValidating_ThenPreservesWarningAndDoesNotCollapseToSuccess()
    {
        var observation = ParseElement("""
            {
                "resourceType": "Observation",
                "id": "obs-warn",
                "status": "final",
                "code": { "text": "test" },
                "valueQuantity": { "value": 42 }
            }
            """);
        var warningCheck = new WarningOnlyCheck("choice-warn", "Non-fatal choice warning");
        var warningSchema = new ValidationSchema("http://example.org/Quantity", "Quantity", [], [warningCheck], []);
        var check = new ChoiceVariantNestedCheck("valueQuantity", isCollection: false, warningSchema);

        var result = check.Validate(observation, CompatibilitySettings, ValidationState.ForRoot(observation));

        result.IsValid.ShouldBeTrue();
        ReferenceEquals(result, ValidationResult.Success()).ShouldBeFalse();
        result.Issues.ShouldHaveSingleItem();
        result.Issues[0].Code.ShouldBe("choice-warn");
        result.Issues[0].Severity.ShouldBe(IssueSeverity.Warning);
    }

    [Fact]
    public void GivenNestedCollectionOneLevelBeforeMaxNestingDepth_WhenInnerCheckExceedsLimit_ThenPreservesWarningWithIndexedLocation()
    {
        var patient = ParseElement("""
            {
                "resourceType": "Patient",
                "id": "pat-depth",
                "contact": [
                    { "name": { "family": "First" } },
                    { "name": { "family": "Second" } }
                ]
            }
            """);

        var innerSchema = new ValidationSchema("http://example.org/HumanName", "HumanName", [], [], []);
        var innerNameCheck = new NestedComplexTypeCheck("name", isCollection: false, innerSchema);
        var contactSchema = new ValidationSchema("http://example.org/Contact", "BackboneElement", [], [innerNameCheck], []);
        var outerContactCheck = new NestedComplexTypeCheck("contact", isCollection: true, contactSchema);

        var state = ValidationState.ForRoot(patient);
        for (var i = 0; i < ValidationState.MaxNestingDepth - 1; i++)
        {
            state.TryDescend(out state).ShouldBeTrue();
        }

        var result = outerContactCheck.Validate(patient, CompatibilitySettings, state);

        result.IsValid.ShouldBeTrue();
        ReferenceEquals(result, ValidationResult.Success()).ShouldBeFalse();
        result.Issues.Count.ShouldBe(2);
        result.Issues[0].Code.ShouldBe("validation-nesting-limit");
        result.Issues[0].Severity.ShouldBe(IssueSeverity.Warning);
        result.Issues[0].Path.ShouldBe("contact[0].name");
        result.Issues[1].Code.ShouldBe("validation-nesting-limit");
        result.Issues[1].Severity.ShouldBe(IssueSeverity.Warning);
        result.Issues[1].Path.ShouldBe("contact[1].name");
    }

    [Fact]
    public void GivenStructuralShapeViolations_WhenValidating_ThenReportsExactPathsCodesAndOrdering()
    {
        var patient = ParseElement("""
            {
                "resourceType": "Patient",
                "id": "pat-bad-shape",
                "name": [null, { "family": "Valid" }, "not-an-object", {}],
                "_name": { "id": "illegal-shadow" }
            }
            """);
        var check = new StructuralShapeCheck("name", isPrimitive: false, isCollection: true, isBackbone: false, string.Empty);

        var result = check.Validate(patient, CompatibilitySettings, ValidationState.ForRoot(patient));

        result.IsValid.ShouldBeFalse();
        result.Issues.Select(i => (i.Code, i.Path)).ShouldBe(
        [
            ("structure-null", "Patient.name[0]"),
            ("structure-1", "Patient.name[2]"),
            ("ele-1", "Patient.name[3]"),
            ("structure-1", "Patient.name"),
        ]);
    }

    [Fact]
    public void GivenPrimitiveShadowArrayViolations_WhenValidatingStructuralShape_ThenReportsExactPathsCodesAndOrdering()
    {
        var patient = ParseElement("""
            {
                "resourceType": "Patient",
                "name": [
                    {
                        "given": [null, "Jane"],
                        "_given": [
                            { "id": "id-only-no-ext", "bogus": true },
                            "not-an-object"
                        ]
                    }
                ]
            }
            """);
        var nameElement = patient.Children("name")[0];
        var check = new StructuralShapeCheck("given", isPrimitive: true, isCollection: true, isBackbone: false, "string");

        var result = check.Validate(nameElement, CompatibilitySettings, ValidationState.ForRoot(patient));

        result.IsValid.ShouldBeFalse();
        result.Issues.Select(i => (i.Code, i.Path)).ShouldBe(
        [
            ("structure-1", "Patient.name[0].given[0]"),
            ("ele-1", "Patient.name[0].given[0]"),
            ("structure-1", "Patient.name[0].given[1]"),
        ]);
    }

    [Fact]
    public void GivenMultipleEmptyArrays_WhenValidatingWithEmptyArrayCheck_ThenReportsExactPathsCodesAndOrdering()
    {
        var element = ParseElement("""
            {
                "resourceType": "DocumentReference",
                "status": "current",
                "contained": [],
                "identifier": [],
                "category": [
                    { "coding": [] },
                    { "coding": [{ "system": "http://example.org", "code": "a" }], "extension": [] }
                ]
            }
            """);
        var check = new EmptyArrayCheck();

        var result = check.Validate(element, CompatibilitySettings, ValidationState.ForRoot(element));

        result.IsValid.ShouldBeFalse();
        result.Issues.Select(i => (i.Code, i.Path)).ShouldBe(
        [
            ("invalid", "DocumentReference.identifier"),
            ("invalid", "DocumentReference.category[0].coding"),
            ("invalid", "DocumentReference.category[1].extension"),
        ]);
    }

    [Fact]
    public void GivenInvalidExtension_WhenValidatingAtSpecAndCompatibilityDepth_ThenReportsExpectedIssues()
    {
        var relativeExtPatient = ParseElement("""
            {
                "resourceType": "Patient",
                "id": "pat-ext",
                "extension": [
                    { "url": "relative-url", "valueString": "v" }
                ]
            }
            """);
        var unknownPropExtensionPatient = ParseElement("""
            {
                "resourceType": "Patient",
                "id": "pat-ext-bad-prop",
                "extension": [
                    { "url": "http://example.org/ext", "unknownProp": "v" }
                ]
            }
            """);
        var missingUrlPatient = ParseElement("""
            {
                "resourceType": "Patient",
                "id": "pat-ext-missing",
                "extension": [
                    { "valueString": "v" }
                ]
            }
            """);
        var schema = GetSchema("Patient");

        var compatRelativeResult = schema.Validate(relativeExtPatient, CompatibilitySettings);
        var specRelativeResult = schema.Validate(relativeExtPatient, SpecSettings);
        var compatUnknownPropResult = schema.Validate(unknownPropExtensionPatient, CompatibilitySettings);
        var specMissingUrlResult = schema.Validate(missingUrlPatient, SpecSettings);

        ReferenceEquals(compatRelativeResult, ValidationResult.Success()).ShouldBeTrue();
        specRelativeResult.IsValid.ShouldBeFalse();
        specRelativeResult.Issues.ShouldContain(i => i.Code == "extension-url-relative" && i.Path == "Patient.extension[0]");

        compatUnknownPropResult.IsValid.ShouldBeFalse();
        compatUnknownPropResult.Issues.ShouldContain(i => i.Path == "Patient.extension[0].unknownProp");

        specMissingUrlResult.IsValid.ShouldBeFalse();
        specMissingUrlResult.Issues.ShouldContain(i => i.Code == "cardinality-violation" && i.Path == "Patient.extension[0].url");
    }

    [Fact]
    public void GivenMissingResourceType_WhenValidatingWithJsonStructureCheck_ThenReportsExactError()
    {
        var missingTypeElement = ParseElement("""{ "id": "no-type" }""");
        var check = new JsonStructureCheck();

        var result = check.Validate(missingTypeElement, CompatibilitySettings, ValidationState.ForRoot(missingTypeElement));

        result.IsValid.ShouldBeFalse();
        result.Issues.ShouldHaveSingleItem();
        result.Issues[0].Code.ShouldBe("structure-1");
        result.Issues[0].Severity.ShouldBe(IssueSeverity.Error);
    }

    [Fact]
    public void GivenMixedProfileChecks_WhenValidatingAtCompatibilityAndFullDepth_ThenCompatibilityRunsOnlyMarkedChecksInExactOrder()
    {
        var log = new List<string>();
        var compat1 = new RecordingCompatibilityCheck("compat-1", log);
        var fullOnly1 = new RecordingProfileCheck("full-1", log);
        var compat2 = new RecordingCompatibilityCheck("compat-2", log);
        var fullOnly2 = new RecordingProfileCheck("full-2", log);

        var schema = new ValidationSchema(
            "http://example.org/Custom",
            "Patient",
            [],
            [],
            [fullOnly1, compat1, fullOnly2, compat2]);

        var patient = ParseElement("""{ "resourceType": "Patient", "id": "p1" }""");

        var compatResult = schema.Validate(patient, CompatibilitySettings);
        log.ShouldBe(["compat-1", "compat-2"]);
        compatResult.Issues.Select(i => i.Code).ShouldBe(["compat-1", "compat-2"]);

        // Second Compatibility call exercises the cached pre-partitioned array.
        log.Clear();
        var secondCompatResult = schema.Validate(patient, CompatibilitySettings);
        log.ShouldBe(["compat-1", "compat-2"]);
        secondCompatResult.Issues.Select(i => i.Code).ShouldBe(["compat-1", "compat-2"]);

        log.Clear();
        var fullResult = schema.Validate(patient, FullSettings);
        log.ShouldBe(["full-1", "compat-1", "full-2", "compat-2"]);
        fullResult.Issues.Select(i => i.Code).ShouldBe(["full-1", "compat-1", "full-2", "compat-2"]);
    }

    [Fact]
    public void GivenComposedSchemasWithCompatibilityChecks_WhenValidatingAtCompatibilityDepth_ThenPreservesOrderAcrossSchemas()
    {
        var log = new List<string>();
        var schemaA = new ValidationSchema(
            "http://example.org/A",
            "Patient",
            [],
            [],
            [new RecordingProfileCheck("a-full", log), new RecordingCompatibilityCheck("a-compat", log)]);
        var schemaB = new ValidationSchema(
            "http://example.org/B",
            "Patient",
            [],
            [],
            [new RecordingCompatibilityCheck("b-compat", log), new RecordingProfileCheck("b-full", log)]);

        var composed = ValidationSchema.Compose([schemaA, schemaB]);
        var patient = ParseElement("""{ "resourceType": "Patient", "id": "p2" }""");

        var result = composed.Validate(patient, CompatibilitySettings);

        log.ShouldBe(["a-compat", "b-compat"]);
        result.Issues.Select(i => i.Code).ShouldBe(["a-compat", "b-compat"]);
    }

    [Fact]
    public void GivenInvalidValueSetAndCodeSystem_WhenValidatingAtCompatibilityDepth_ThenAllFourCompatibilityConformanceChecksReportIssues()
    {
        var invalidValueSet = ParseElement("""
            {
                "resourceType": "ValueSet",
                "id": "vs-invalid",
                "status": "active",
                "compose": {
                    "include": [
                        {
                            "system": "not-absolute",
                            "filter": [
                                { "property": "notSelectable", "op": "=", "value": "1" }
                            ]
                        }
                    ]
                }
            }
            """);
        var invalidCodeSystem = ParseElement("""
            {
                "resourceType": "CodeSystem",
                "id": "cs-invalid",
                "status": "active",
                "content": "complete",
                "supplements": "http://example.org/CodeSystem/base",
                "property": [
                    { "code": "effective", "type": "dateTime" }
                ],
                "concept": [
                    {
                        "code": "X",
                        "property": [
                            { "code": "effective", "valueBoolean": true }
                        ]
                    }
                ]
            }
            """);

        var vsResult = GetSchema("ValueSet").Validate(invalidValueSet, CompatibilitySettings);
        var csResult = GetSchema("CodeSystem").Validate(invalidCodeSystem, CompatibilitySettings);

        vsResult.IsValid.ShouldBeFalse();
        vsResult.Issues.ShouldContain(i => i.Code == "vs-1");
        vsResult.Issues.ShouldContain(i => i.Code == "vsf-1" && i.Path == "ValueSet.compose.include[0].filter[0].value");

        csResult.IsValid.ShouldBeFalse();
        csResult.Issues.ShouldContain(i => i.Code == "csc-1");
        csResult.Issues.ShouldContain(i => i.Code == "csp-1" && i.Path == "CodeSystem.concept[0].property[0]");
    }

    [Fact]
    public void GivenValidationStateGlobalState_WhenAccessingCacheAndReferenceIndex_ThenLazilyInitializesAndReusesInstances()
    {
        var patient = ParseElement("""
            {
                "resourceType": "Patient",
                "id": "p-state",
                "contained": [
                    { "resourceType": "Organization", "id": "org1", "name": "Acme" }
                ]
            }
            """);
        var state = ValidationState.ForRoot(patient);

        var cache1 = state.Global.Cache;
        cache1["key"] = "value";
        var cache2 = state.Global.Cache;

        ReferenceEquals(cache1, cache2).ShouldBeTrue();
        cache2["key"].ShouldBe("value");

        var index1 = state.Global.ReferenceIndexFor(patient);
        var index2 = state.Global.ReferenceIndexFor(patient);

        ReferenceEquals(index1, index2).ShouldBeTrue();
        index1.Resolve("#org1", "Patient.managingOrganization")?.InstanceType.ShouldBe("Organization");
    }

    private static IElement ParseElement(string json)
    {
        var node = JsonNode.Parse(json);
        return JsonNodeSourceNode.Create(node).ToElement(Schema);
    }

    private static ValidationSchema GetSchema(string resourceType) =>
        Resolver.GetSchema($"http://hl7.org/fhir/StructureDefinition/{resourceType}")
        ?? throw new InvalidOperationException($"No schema found for {resourceType}.");

    private sealed class WarningOnlyCheck(string code, string message) : IValidationCheck
    {
        public ValidationResult Validate(IElement element, ValidationSettings settings, ValidationState state) =>
            new(isValid: true, issues: [new ValidationIssue(IssueSeverity.Warning, code, element.Location, message)]);
    }

    private sealed class RecordingProfileCheck(string code, List<string> log) : IValidationCheck
    {
        public ValidationResult Validate(IElement element, ValidationSettings settings, ValidationState state)
        {
            log.Add(code);
            return new ValidationResult(
                isValid: true,
                issues: [new ValidationIssue(IssueSeverity.Warning, code, element.Location, code)]);
        }
    }

    private sealed class RecordingCompatibilityCheck(string code, List<string> log)
        : IValidationCheck, ICompatibilityConformanceCheck
    {
        public ValidationResult Validate(IElement element, ValidationSettings settings, ValidationState state)
        {
            log.Add(code);
            return new ValidationResult(
                isValid: true,
                issues: [new ValidationIssue(IssueSeverity.Warning, code, element.Location, code)]);
        }
    }
}
