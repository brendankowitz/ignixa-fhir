// -------------------------------------------------------------------------------------------------
// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable disable

using Shouldly;
using Ignixa.Abstractions;
using Ignixa.Application.Features.Search;
using Ignixa.Application.Infrastructure;
using Ignixa.Application.Features.Experimental.Transform;
using Ignixa.Domain.Abstractions;
using Ignixa.FhirMappingLanguage.Parser;
using Ignixa.FhirMappingLanguage.Registry;
using Ignixa.FhirPath.Evaluation;
using Ignixa.Models;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Generated;
using Ignixa.Validation.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;
using Ignixa.Serialization.TestSupport;

namespace Ignixa.Application.Tests.Features.Transform;

/// <summary>
/// Integration tests for TransformResourceHandler.
/// Tests the FHIR $transform operation error handling and parameter validation.
/// </summary>
public class TransformResourceHandlerTests
{
    private readonly IPackageResourceRepository _repository;
    private readonly IMapRegistry _mapRegistry;
    private readonly MappingParser _mappingParser;
    private readonly StructureMapParser _structureMapParser;
    private readonly IFhirVersionContext _versionContext;
    private readonly IFhirRequestContextAccessor _contextAccessor;
    private readonly ConceptMapResolverService _conceptMapService;
    private readonly MapRegistryCache _mapCache;
    private readonly TransformResourceHandler _handler;

    public TransformResourceHandlerTests()
    {
        _repository = Substitute.For<IPackageResourceRepository>();
        _mapRegistry = Substitute.For<IMapRegistry>();
        _mappingParser = new MappingParser();
        _structureMapParser = new StructureMapParser();

        // Use real R4 schema provider for Transform tests
        _versionContext = Substitute.For<IFhirVersionContext>();
        var r4Schema = new R4CoreSchemaProvider();
        _versionContext.GetSchemaProvider(FhirVersion.R4, Arg.Any<int?>())
            .Returns(r4Schema);

        // Mock IFhirRequestContextAccessor with test context
        _contextAccessor = Substitute.For<IFhirRequestContextAccessor>();
        var mockContext = new FhirRequestContext
        {
            TenantId = 1,
            FhirVersion = FhirVersion.R4
        };
        _contextAccessor.RequestContext.Returns(mockContext);

        // ConceptMapResolverService for translate() function support
        var mockTerminologyService = Substitute.For<ITerminologyService>();
        _conceptMapService = new ConceptMapResolverService(
            mockTerminologyService,
            NullLogger<ConceptMapResolverService>.Instance);

        // TransformResourceHandler now uses MapRegistryCache
        _mapCache = Substitute.For<MapRegistryCache>(
            _repository,
            _structureMapParser,
            NullLogger<MapRegistryCache>.Instance);

        _handler = CreateHandler(TimeSpan.FromSeconds(30));
    }

    private TransformResourceHandler CreateHandler(
        TimeSpan timeout,
        ILogger<FhirPathExpressionCache> cacheLogger = null)
    {
        // FhirPathEvaluatorWithTimeout needs real instances (can't mock due to constructor)
        var fhirPathParser = new Ignixa.FhirPath.Parser.FhirPathParser();
        var expressionCache = new FhirPathExpressionCache(
            fhirPathParser,
            cacheLogger ?? NullLogger<FhirPathExpressionCache>.Instance);
        var fhirPathEvaluator = new Ignixa.FhirPath.Evaluation.FhirPathEvaluator();
        var fhirPathEvaluatorWithTimeout = new FhirPathEvaluatorWithTimeout(
            expressionCache,
            fhirPathEvaluator,
            NullLogger<FhirPathEvaluatorWithTimeout>.Instance,
            timeout);

        return new TransformResourceHandler(
            _mapCache,
            _mappingParser,
            _structureMapParser,
            _conceptMapService,
            fhirPathParser,
            fhirPathEvaluator,
            fhirPathEvaluatorWithTimeout,
            _versionContext,
            _contextAccessor,
            NullLogger<TransformResourceHandler>.Instance);
    }

    #region Error Handling Tests

    [Fact]
    public async Task GivenMissingContentParameter_WhenTransforming_ThenThrowsException()
    {
        // Arrange
        var validFml = "map 'http://example.org/test/Map' = 'TestMap' group Main(source src, target tgt) {}";

        var command = new TransformResourceCommand(
            SrcMaps: [validFml],
            Content: null); // Missing required parameter

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await _handler.HandleAsync(command, CancellationToken.None));

        exception.Message.ShouldContain("Content parameter is required");
    }

    [Fact]
    public async Task GivenNoMappingSource_WhenTransforming_ThenThrowsException()
    {
        // Arrange
        var sourcePatient = CreatePatient("patient-no-map", "Test", "User", "male", "2000-01-01");

        var command = new TransformResourceCommand(
            Source: null,
            SourceMap: null,
            SrcMaps: null,
            Content: sourcePatient);

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await _handler.HandleAsync(command, CancellationToken.None));

        exception.Message.ShouldContain("No mapping source provided");
    }

    [Fact]
    public async Task GivenInvalidFmlText_WhenTransforming_ThenThrowsException()
    {
        // Arrange
        var invalidFml = "map 'invalid syntax here'";
        var sourcePatient = CreatePatient("patient-123", "Doe", "John", "male", "1990-01-15");

        var command = new TransformResourceCommand(
            SrcMaps: [invalidFml],
            Content: sourcePatient);

        // Act & Assert
        await Assert.ThrowsAsync<Ignixa.Domain.Exceptions.BadRequestException>(
            async () => await _handler.HandleAsync(command, CancellationToken.None));
    }

    [Fact]
    public async Task GivenAMapWhoseFhirPathIsNestedBeyondTheParserLimit_WhenTransforming_ThenTheRequestIsBad()
    {
        // Arrange: the FHIRPath parser refuses the where() clause with FormatException, which must reach the client
        // as a bad request, not as a server error.
        var nested = new string('(', 17) + "true" + new string(')', 17);
        var fml = $$"""
            map 'http://example.org/Nested' = 'Nested'
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as source
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as target
            group Transform(source src : Patient, target tgt : Patient) {
              src.id as v where ({{nested}}) -> tgt.id = v;
            }
            """;
        var command = new TransformResourceCommand(SrcMaps: [fml], Content: CreatePatient("patient-123", "Doe", "John", "male", "1990-01-15"));

        // Act
        var exception = await Should.ThrowAsync<Ignixa.Domain.Exceptions.BadRequestException>(
            async () => await _handler.HandleAsync(command, CancellationToken.None));

        // Assert
        exception.InnerException.ShouldBeOfType<FormatException>();
        exception.Message.ShouldBe("A FHIRPath expression in the map is not valid.");
    }

    [Fact]
    public async Task GivenAMapWithAShortOutOfRangeLiteral_WhenTransforming_ThenNoDiagnosticEchoesTheLiteral()
    {
        // Arrange - shorter than LogSafeText.DefaultMaxLength, so truncation alone cannot hide it.
        const string Literal = "123456789012";
        var fml = $$"""
            map 'http://example.org/OutOfRange' = 'OutOfRange'
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as source
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as target
            group Transform(source src : Patient, target tgt : Patient) {
              src.id as v where (a = {{Literal}}) -> tgt.id = v;
            }
            """;
        var command = new TransformResourceCommand(SrcMaps: [fml], Content: CreatePatient("patient-123", "Doe", "John", "male", "1990-01-15"));
        var cacheLogger = new RecordingLogger<FhirPathExpressionCache>();
        var handler = CreateHandler(TimeSpan.FromSeconds(30), cacheLogger);

        // Act
        var exception = await Should.ThrowAsync<Ignixa.Domain.Exceptions.BadRequestException>(
            async () => await handler.HandleAsync(command, CancellationToken.None));

        // Assert
        exception.InnerException.ShouldBeOfType<FormatException>();
        exception.Message.ShouldBe("A FHIRPath expression in the map is not valid.");
        exception.Message.ShouldNotContain(Literal);
        exception.Issues.ShouldNotBeEmpty();
        exception.Issues.ShouldAllBe(issue => !issue.Diagnostics.Contains(Literal, StringComparison.Ordinal));
        cacheLogger.Entries.ShouldNotBeEmpty();
        cacheLogger.Entries.ShouldAllBe(entry => !entry.Contains(Literal, StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAValidMapAndASourceValueItsCastCannotConvert_WhenTransforming_ThenTheFailureBlamesNeitherFhirPathNorQuotesTheValue()
    {
        // Arrange - a regression: every expression in the map parses; cast() fails on the source's id with a
        // FormatException that quotes it, which used to be reported as an invalid FHIRPath expression, value included.
        const string SourceValue = "zq-private-9731";
        var fml = """
            map 'http://example.org/Cast' = 'Cast'
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as source
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as target
            group Transform(source src : Patient, target tgt : Patient) {
              src.id as v -> tgt.multipleBirthInteger = cast(v, 'integer');
            }
            """;
        var command = new TransformResourceCommand(SrcMaps: [fml], Content: CreatePatient(SourceValue, "Doe", "John", "male", "1990-01-15"));

        // Act
        var exception = await Should.ThrowAsync<Ignixa.Domain.Exceptions.BadRequestException>(
            async () => await _handler.HandleAsync(command, CancellationToken.None));

        // Assert
        exception.InnerException.ShouldBeOfType<FormatException>().Message.ShouldContain(SourceValue);
        exception.Message.ShouldNotContain("FHIRPath");
        exception.Message.ShouldNotContain(SourceValue);
        exception.Issues.ShouldNotBeEmpty();
        exception.Issues.ShouldAllBe(issue => !issue.Diagnostics.Contains(SourceValue) && !issue.Diagnostics.Contains("FHIRPath"));
    }

    [Fact]
    public async Task GivenAMapConditionWhoseEvaluationQuotesASourceValue_WhenTransforming_ThenTheRequestIsBadAndNoDiagnosticEchoesTheValue()
    {
        // Arrange - every expression parses; matches() compiles the source's family as a pattern and fails at runtime
        // with a FhirPathEvaluationException that quotes it.
        const string SourceValue = "private[";
        var fml = """
            map 'http://example.org/Matches' = 'Matches'
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as source
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as target
            group Transform(source src : Patient, target tgt : Patient) {
              src.name as vn where (family.matches(family)) -> tgt.name = vn;
            }
            """;
        var command = new TransformResourceCommand(SrcMaps: [fml], Content: CreatePatient("patient-123", SourceValue, "John", "male", "1990-01-15"));

        // Act
        var exception = await Should.ThrowAsync<Ignixa.Domain.Exceptions.BadRequestException>(
            async () => await _handler.HandleAsync(command, CancellationToken.None));

        // Assert
        exception.InnerException.ShouldBeOfType<FhirPathEvaluationException>().Message.ShouldContain(SourceValue);
        exception.Message.ShouldNotContain(SourceValue);
        exception.Issues.ShouldNotBeEmpty();
        exception.Issues.ShouldAllBe(issue => !issue.Diagnostics.Contains(SourceValue, StringComparison.Ordinal));
    }

    // A client that disconnects cancels the request: the transform stops at its next rule and the cancellation surfaces as itself,
    // not as a failed transformation.
    [Fact]
    public async Task GivenACancelledRequest_WhenTransforming_ThenTheTransformStopsWithACancellation()
    {
        // Arrange
        var fml = """
            map 'http://example.org/Cancelled' = 'Cancelled'
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as source
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as target
            group Transform(source src : Patient, target tgt : Patient) {
              src.id -> tgt.id;
            }
            """;
        var command = new TransformResourceCommand(SrcMaps: [fml], Content: CreatePatient("patient-123", "Doe", "John", "male", "1990-01-15"));

        // Act & Assert
        await Should.ThrowAsync<OperationCanceledException>(
            async () => await _handler.HandleAsync(command, new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task GivenAMapWhoseFhirPathRunsAway_WhenTransforming_ThenTheConfiguredTimeoutStopsItAsTooCostly()
    {
        // Arrange - new behaviour for #531 (does not compile at the branch base): the map is the request's, and its where() clause is nine nested projections
        // over ten items (10^9 of pure CPU). Experimental:Transform:TimeoutSeconds was never read, and the evaluator
        // could not be interrupted once it started, so this ran to completion.
        const string tenItems = "(1|2|3|4|5|6|7|8|9|10)";
        var crossProduct = string.Concat(Enumerable.Repeat(tenItems + ".select(", 8)) + tenItems + new string(')', 8);
        var fml = $$"""
            map 'http://example.org/Runaway' = 'Runaway'
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as source
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as target
            group Transform(source src : Patient, target tgt : Patient) {
              src.id as v where ({{crossProduct}}.count() > 0) -> tgt.id = v;
            }
            """;
        var command = new TransformResourceCommand(SrcMaps: [fml], Content: CreatePatient("patient-123", "Doe", "John", "male", "1990-01-15"));
        var handler = CreateHandler(TimeSpan.FromMilliseconds(100));

        // Act & Assert
        await Should.ThrowAsync<Ignixa.Domain.Exceptions.RequestTooCostlyException>(
            async () => await handler.HandleAsync(command, CancellationToken.None));
    }

    [Fact]
    public async Task GivenAMapRegexTimeoutReadingAPatternFromSource_WhenTransforming_ThenNoDiagnosticEchoesTheValue()
    {
        // Arrange - lookahead forces backtracking; timeout message quotes the pattern read from the source field.
        const string Pattern = "(?=(a+)+b)|private";
        var fml = """
            map 'http://example.org/RegexTimeout' = 'RegexTimeout'
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as source
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as target
            group Transform(source src : Patient, target tgt : Patient) {
              src.name as vn where (given.first().matches(family)) -> tgt.name = vn;
            }
            """;
        var command = new TransformResourceCommand(
            SrcMaps: [fml],
            Content: CreatePatient("patient-123", Pattern, new string('a', 40) + "!", "male", "1990-01-15"));
        var handler = CreateHandler(TimeSpan.FromMilliseconds(100));

        // Act
        var exception = await Should.ThrowAsync<Ignixa.Domain.Exceptions.RequestTooCostlyException>(
            async () => await handler.HandleAsync(command, CancellationToken.None));

        // Assert
        exception.Message.ShouldNotContain("private");
        exception.Issues.ShouldNotBeEmpty();
        exception.Issues.ShouldAllBe(issue => !issue.Diagnostics.Contains("private", StringComparison.Ordinal));
    }

    #endregion

    #region Mutation Verification Tests

    /// <summary>
    /// Integration test for Transform mutation strategy.
    /// Verifies that Transform operations actually mutate target resources (not just store variables).
    ///
    /// This test uses a real R4 schema provider to properly navigate source properties.
    /// See: docs/investigations/transform-mutation-strategy.md for implementation details.
    /// </summary>
    [Fact]
    public async Task GivenPatientSimplifyMap_WhenTransforming_ThenCopiesFieldsToTarget()
    {
        // Arrange - Create source patient with data
        var sourcePatientJson = """
            {
                "resourceType": "Patient",
                "id": "patient-123",
                "gender": "male",
                "birthDate": "1990-01-15",
                "active": true,
                "name": [{
                    "use": "official",
                    "family": "Doe",
                    "given": ["John", "Jacob"]
                }]
            }
            """;

        var sourcePatient = JsonSourceNodeFactory.Parse<ResourceJsonNode>(sourcePatientJson);

        // FML that copies fields from source to target
        var fml = """
            map 'http://example.org/PatientSimplify' = 'PatientSimplify'

            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as source
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias SimplePatient as target

            group Transform(source src : Patient, target tgt : SimplePatient) {
              src.id -> tgt.id;
              src.gender -> tgt.gender;
              src.birthDate -> tgt.birthDate;
              src.active -> tgt.active;
              src.name as vn -> tgt.name = vn;
            }
            """;

        var command = new TransformResourceCommand(
            Source: null,
            SourceMap: null,
            SrcMaps: [fml],
            SupportingMaps: null,
            Content: sourcePatient);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert - Verify target resource was actually mutated
        result.ShouldNotBeNull("transform should return a result");
        result.ResourceType.ShouldBe("Patient", "target should be a Patient resource");

        // Verify MutableNode has the copied properties
        result.MutableNode().ShouldNotBeNull("MutableNode should be populated");

        // Check primitive values
        result.MutableNode()!["id"]?.GetValue<string>().ShouldBe("patient-123", "id should be copied");
        result.MutableNode()["gender"]?.GetValue<string>().ShouldBe("male", "gender should be copied");
        result.MutableNode()["birthDate"]?.GetValue<string>().ShouldBe("1990-01-15", "birthDate should be copied");
        result.MutableNode()["active"]?.GetValue<bool>().ShouldBe(true, "active should be copied");

        // Check complex object (name array)
        result.MutableNode()["name"].ShouldNotBeNull("name should be copied");
        var nameArray = result.MutableNode()["name"]!.AsArray();
        nameArray.Count.ShouldBe(1, "should have one name");

        var name = nameArray[0]!.AsObject();
        name["use"]?.GetValue<string>().ShouldBe("official", "name.use should be copied");
        name["family"]?.GetValue<string>().ShouldBe("Doe", "name.family should be copied");

        var givenArray = name["given"]!.AsArray();
        givenArray.Count.ShouldBe(2, "should have two given names");
        givenArray[0]?.GetValue<string>().ShouldBe("John");
        givenArray[1]?.GetValue<string>().ShouldBe("Jacob");
    }

    /// <summary>
    /// Test that proves actual mutation is happening by adding literal values not present in source.
    /// If only variable storage was happening, these literal values would not appear in the result.
    /// </summary>
    [Fact]
    public async Task GivenPatientWithMissingFields_WhenTransforming_ThenAddsLiteralValues()
    {
        // Arrange - Create a minimal Patient (missing active and gender)
        var sourcePatientJson = """
            {
                "resourceType": "Patient",
                "id": "patient-456",
                "birthDate": "1990-01-01",
                "name": [{
                    "family": "Test"
                }]
            }
            """;

        var sourcePatient = JsonSourceNodeFactory.Parse<ResourceJsonNode>(sourcePatientJson);

        // FML that copies existing fields AND adds literal values not in source
        var fml = """
            map 'http://example.org/PatientEnrich' = 'PatientEnrich'

            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias Patient as source
            uses 'http://hl7.org/fhir/StructureDefinition/Patient' alias EnrichedPatient as target

            group Transform(source src : Patient, target tgt : EnrichedPatient) {
              src.id -> tgt.id;
              src.birthDate -> tgt.birthDate;
              src.name -> tgt.name;
              src -> tgt.active = true "Add active flag";
              src -> tgt.gender = 'unknown' "Add default gender";
            }
            """;

        var command = new TransformResourceCommand(
            Source: null,
            SourceMap: null,
            SrcMaps: [fml],
            SupportingMaps: null,
            Content: sourcePatient);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert - Verify copied fields
        result.ShouldNotBeNull();
        result.MutableNode()!["id"]?.GetValue<string>().ShouldBe("patient-456", "id should be copied");
        result.MutableNode()["birthDate"]?.GetValue<string>().ShouldBe("1990-01-01", "birthDate should be copied");
        result.MutableNode()["name"].ShouldNotBeNull("name should be copied");

        // CRITICAL: Verify literal values were added via mutation (not just stored in variables)
        result.MutableNode()["active"]?.GetValue<bool>().ShouldBe(true,
            "active literal value should be mutated into target - if this fails, mutation is not working");
        result.MutableNode()["gender"]?.GetValue<string>().ShouldBe("unknown",
            "gender literal value should be mutated into target - if this fails, mutation is not working");
    }

    #endregion

    #region StructureMap JSON Resource Tests

    /// <summary>
    /// Regression test for $transform with inline StructureMap resource (sourceMap parameter).
    /// Bug: When using sourceMap (JSON StructureMap) instead of srcMap (FML text), the
    /// transformation produces an empty Patient with only resourceType populated.
    ///
    /// The FML-based transform (src.id -> tgt.id) works correctly but the equivalent
    /// JSON StructureMap structure[] and group[] parsing fails to produce working transforms.
    /// </summary>
    [Fact]
    public async Task GivenStructureMapJsonResource_WhenTransforming_ThenCopiesFieldsToTarget()
    {
        // Arrange - Create source patient
        var sourcePatientJson = """
            {
                "resourceType": "Patient",
                "id": "inline-map-test",
                "name": [{
                    "family": "Smith",
                    "given": ["Bob"]
                }]
            }
            """;
        var sourcePatient = JsonSourceNodeFactory.Parse<ResourceJsonNode>(sourcePatientJson);

        // Create inline StructureMap as JSON resource (same as user's failing request)
        var structureMapJson = """
            {
                "resourceType": "StructureMap",
                "id": "patient-name-copy",
                "url": "http://example.org/StructureMap/PatientNameCopy",
                "name": "PatientNameCopy",
                "status": "draft",
                "structure": [
                    {
                        "url": "http://hl7.org/fhir/StructureDefinition/Patient",
                        "mode": "source",
                        "alias": "Patient"
                    },
                    {
                        "url": "http://hl7.org/fhir/StructureDefinition/Patient",
                        "mode": "target",
                        "alias": "PatientOut"
                    }
                ],
                "group": [
                    {
                        "name": "Transform",
                        "typeMode": "none",
                        "input": [
                            {
                                "name": "src",
                                "type": "Patient",
                                "mode": "source"
                            },
                            {
                                "name": "tgt",
                                "type": "PatientOut",
                                "mode": "target"
                            }
                        ],
                        "rule": [
                            {
                                "name": "copyId",
                                "source": [
                                    {
                                        "context": "src",
                                        "element": "id",
                                        "variable": "vid"
                                    }
                                ],
                                "target": [
                                    {
                                        "context": "tgt",
                                        "element": "id",
                                        "transform": "copy",
                                        "parameter": [
                                            {
                                                "valueId": "vid"
                                            }
                                        ]
                                    }
                                ]
                            },
                            {
                                "name": "copyName",
                                "source": [
                                    {
                                        "context": "src",
                                        "element": "name",
                                        "variable": "vn"
                                    }
                                ],
                                "target": [
                                    {
                                        "context": "tgt",
                                        "element": "name",
                                        "transform": "copy",
                                        "parameter": [
                                            {
                                                "valueId": "vn"
                                            }
                                        ]
                                    }
                                ]
                            }
                        ]
                    }
                ]
            }
            """;
        var structureMap = JsonSourceNodeFactory.Parse<StructureMap>(structureMapJson);

        var command = new TransformResourceCommand(
            Source: null,
            SourceMap: structureMap,
            SrcMaps: null,
            SupportingMaps: null,
            Content: sourcePatient);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert - Verify the target resource was properly transformed
        result.ShouldNotBeNull("transform should return a result");
        result.ResourceType.ShouldBe("Patient", "target should be a Patient resource");

        // These assertions fail due to the bug - StructureMap JSON parsing doesn't produce working transforms
        result.MutableNode()!["id"]?.GetValue<string>().ShouldBe("inline-map-test",
            "id should be copied via StructureMap JSON transform - BUG: returns null");

        result.MutableNode()["name"].ShouldNotBeNull("name should be copied via StructureMap JSON transform - BUG: returns null");
        var nameArray = result.MutableNode()["name"]!.AsArray();
        nameArray.Count.ShouldBe(1, "should have one name");

        var name = nameArray[0]!.AsObject();
        name["family"]?.GetValue<string>().ShouldBe("Smith", "name.family should be copied");
        name["given"]!.AsArray()[0]?.GetValue<string>().ShouldBe("Bob", "name.given[0] should be copied");
    }

    #endregion

    #region Helper Methods

    /// <summary>
    /// Creates a test Patient resource with specified fields.
    /// </summary>
    private ResourceJsonNode CreatePatient(string id, string family, string given, string gender, string birthDate)
    {
        var patientJson = $$"""
            {
              "resourceType": "Patient",
              "id": "{{id}}",
              "name": [
                {
                  "use": "official",
                  "family": "{{family}}",
                  "given": ["{{given}}"]
                }
              ],
              "gender": "{{gender}}",
              "birthDate": "{{birthDate}}"
            }
            """;

        return JsonSourceNodeFactory.Parse<ResourceJsonNode>(patientJson);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter) =>
            Entries.Add(formatter(state, exception));
    }

    #endregion
}
