// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Validation.Abstractions;
using Ignixa.Validation.Checks;
using Ignixa.Validation.Tests.TestHelpers;
using Shouldly;

namespace Ignixa.Validation.Tests.Checks;

public class IdFormatCheckTests
{
    [Fact]
    public void GivenDefaultValidationSettings_WhenCheckingMaxResourceIdLength_ThenDefaultsTo64()
    {
        // Arrange & Act
        var settings = new ValidationSettings();

        // Assert
        settings.MaxResourceIdLength.ShouldBe(ValidationSettings.DefaultMaxResourceIdLength);
        settings.MaxResourceIdLength.ShouldBe(64);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-64)]
    [InlineData(ValidationSettings.MaxAllowedResourceIdLength + 1)]
    public void GivenInvalidMaxResourceIdLength_WhenSettingOnValidationSettings_ThenThrowsArgumentOutOfRangeException(int invalidLimit)
    {
        // Arrange
        var settings = new ValidationSettings();

        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() => settings.MaxResourceIdLength = invalidLimit);
    }

    [Fact]
    public void GivenDefaultLimit_WhenIdIs64Chars_ThenIdFormatCheckPasses()
    {
        // Arrange
        string id64 = new('a', 64);
        var check = new IdFormatCheck();
        var settings = new ValidationSettings();
        IElement element = CreatePatientElement(id64);

        // Act
        ValidationResult result = check.Validate(element, settings, ValidationState.ForRoot(element));

        // Assert
        result.IsValid.ShouldBeTrue();
        result.Issues.ShouldBeEmpty();
    }

    [Fact]
    public void GivenDefaultLimit_WhenIdIs65Chars_ThenIdFormatCheckFails()
    {
        // Arrange
        string id65 = new('a', 65);
        var check = new IdFormatCheck();
        var settings = new ValidationSettings();
        IElement element = CreatePatientElement(id65);

        // Act
        ValidationResult result = check.Validate(element, settings, ValidationState.ForRoot(element));

        // Assert
        result.IsValid.ShouldBeFalse();
        ValidationIssue issue = result.Issues.ShouldHaveSingleItem();
        issue.Code.ShouldBe("id-1");
        issue.Message.ShouldContain("{1,64}");
    }

    [Fact]
    public void GivenCustomLimit128_WhenIdIs80Or128Chars_ThenIdFormatCheckPasses()
    {
        // Arrange
        var check = new IdFormatCheck();
        var settings = new ValidationSettings { MaxResourceIdLength = 128 };

        foreach (int length in new[] { 80, 128 })
        {
            IElement element = CreatePatientElement(new string('a', length));

            // Act
            ValidationResult result = check.Validate(element, settings, ValidationState.ForRoot(element));

            // Assert
            result.IsValid.ShouldBeTrue();
            result.Issues.ShouldBeEmpty();
        }
    }

    [Fact]
    public void GivenCustomLimit128_WhenIdIs129Chars_ThenIdFormatCheckFails()
    {
        // Arrange
        string id129 = new('a', 129);
        var check = new IdFormatCheck();
        var settings = new ValidationSettings { MaxResourceIdLength = 128 };
        IElement element = CreatePatientElement(id129);

        // Act
        ValidationResult result = check.Validate(element, settings, ValidationState.ForRoot(element));

        // Assert
        result.IsValid.ShouldBeFalse();
        ValidationIssue issue = result.Issues.ShouldHaveSingleItem();
        issue.Code.ShouldBe("id-1");
        issue.Message.ShouldContain("{1,128}");
    }

    [Fact]
    public void GivenCustomLimit128_WhenIdContainsInvalidCharacter_ThenIdFormatCheckFails()
    {
        // Arrange
        var check = new IdFormatCheck();
        var settings = new ValidationSettings { MaxResourceIdLength = 128 };
        IElement element = CreatePatientElement("invalid_id");

        // Act
        ValidationResult result = check.Validate(element, settings, ValidationState.ForRoot(element));

        // Assert
        result.IsValid.ShouldBeFalse();
        result.Issues.ShouldHaveSingleItem().Code.ShouldBe("id-1");
    }

    [Fact]
    public void GivenTypeCheckForId_WhenMaxResourceIdLengthIsConfigured_ThenRespectsConfiguredLimit()
    {
        // Arrange
        var check = new TypeCheck("id", "id");
        var defaultSettings = new ValidationSettings();
        var extendedSettings = new ValidationSettings { MaxResourceIdLength = 128 };

        IElement id64 = CreatePatientElement(new string('a', 64));
        IElement id80 = CreatePatientElement(new string('a', 80));
        IElement id129 = CreatePatientElement(new string('a', 129));

        // Act & Assert
        check.Validate(id64, defaultSettings, ValidationState.ForRoot(id64)).IsValid.ShouldBeTrue();
        check.Validate(id80, defaultSettings, ValidationState.ForRoot(id80)).IsValid.ShouldBeFalse();
        check.Validate(id80, extendedSettings, ValidationState.ForRoot(id80)).IsValid.ShouldBeTrue();
        check.Validate(id129, extendedSettings, ValidationState.ForRoot(id129)).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void GivenCustomLimit128_WhenValidatingResourceWith80CharIdAndReferences_ThenSucceeds()
    {
        // Arrange
        string id80 = new('p', 80);
        string version80 = new('v', 80);
        string json = $$"""
            {
              "resourceType": "Observation",
              "id": "{{id80}}",
              "status": "final",
              "code": { "text": "test" },
              "subject": { "reference": "Patient/{{id80}}/_history/{{version80}}" },
              "performer": [
                { "reference": "https://example.org/fhir/Practitioner/{{id80}}" }
              ]
            }
            """;

        var settings = new ValidationSettings
        {
            Depth = ValidationDepth.Spec,
            MaxResourceIdLength = 128,
        };

        // Act
        ValidationResult result = JsonResourceValidator.Validate(json, settings);

        // Assert
        result.IsValid.ShouldBeTrue();
        result.Issues.ShouldNotContain(i => i.Code == "reference-target-unchecked");
    }

    [Fact]
    public void GivenCustomLimit128_WhenValidatingDisallowedTargetWith80CharId_ThenReferenceTargetCheckDetectsMismatch()
    {
        // Arrange
        string id80 = new('o', 80);
        string json = $$"""
            {
              "resourceType": "Observation",
              "id": "obs-1",
              "status": "final",
              "code": { "text": "test" },
              "subject": { "reference": "Organization/{{id80}}" }
            }
            """;

        var extendedSettings = new ValidationSettings
        {
            Depth = ValidationDepth.Spec,
            MaxResourceIdLength = 128,
        };
        var defaultSettings = new ValidationSettings
        {
            Depth = ValidationDepth.Spec,
        };

        // Act
        ValidationResult extendedResult = JsonResourceValidator.Validate(json, extendedSettings);
        ValidationResult defaultResult = JsonResourceValidator.Validate(json, defaultSettings);

        // Assert
        extendedResult.IsValid.ShouldBeFalse();
        extendedResult.Issues.ShouldContain(i => i.Code == "reference-target-type" && i.Path == "Observation.subject");

        defaultResult.IsValid.ShouldBeTrue();
        defaultResult.Issues.ShouldContain(i => i.Code == "reference-target-unchecked" && i.Path == "Observation.subject");
    }

    [Fact]
    public void GivenCustomLimit128_WhenValidatingReferenceWith129CharIdOrVersionId_ThenTreatsReferenceAsUnrecognized()
    {
        // Arrange
        string id129 = new('o', 129);
        string id80 = new('o', 80);
        string version129 = new('v', 129);

        string longIdJson = $$"""
            {
              "resourceType": "Observation",
              "id": "obs-1",
              "status": "final",
              "code": { "text": "test" },
              "subject": { "reference": "Organization/{{id129}}" }
            }
            """;

        string longVersionJson = $$"""
            {
              "resourceType": "Observation",
              "id": "obs-1",
              "status": "final",
              "code": { "text": "test" },
              "subject": { "reference": "Organization/{{id80}}/_history/{{version129}}" }
            }
            """;

        string longAbsoluteVersionJson = $$"""
            {
              "resourceType": "Observation",
              "id": "obs-1",
              "status": "final",
              "code": { "text": "test" },
              "subject": { "reference": "https://example.org/fhir/Organization/{{id80}}/_history/{{version129}}" }
            }
            """;

        var settings = new ValidationSettings
        {
            Depth = ValidationDepth.Spec,
            MaxResourceIdLength = 128,
        };

        // Act
        ValidationResult longIdResult = JsonResourceValidator.Validate(longIdJson, settings);
        ValidationResult longVersionResult = JsonResourceValidator.Validate(longVersionJson, settings);
        ValidationResult longAbsoluteVersionResult = JsonResourceValidator.Validate(longAbsoluteVersionJson, settings);

        // Assert
        longIdResult.Issues.ShouldContain(i => i.Code == "reference-target-unchecked" && i.Path == "Observation.subject");
        longVersionResult.Issues.ShouldContain(i => i.Code == "reference-target-unchecked" && i.Path == "Observation.subject");
        longAbsoluteVersionResult.Issues.ShouldContain(i => i.Code == "reference-target-unchecked" && i.Path == "Observation.subject");
    }

    private static IElement CreatePatientElement(string id)
    {
        var json = JsonNode.Parse($$"""{"resourceType":"Patient","id":"{{id}}"}""")!;
        return JsonNodeSourceNode.Create(json).ToElement(TestSchemaProvider.GetR4Schema());
    }
}
