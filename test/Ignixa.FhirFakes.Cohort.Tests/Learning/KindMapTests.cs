// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

public class KindMapTests
{
    private const string LabProfile = "http://example.org/fhir/StructureDefinition/lab-result";

    [Fact]
    public void GivenUnknownKindNameInByFile_WhenParsed_ThenErrorAtFileStemPath()
    {
        // Arrange
        byte[] json = Utf8("""{"byFile":{"lab-results":"LabResult"}}""");

        // Act
        var exception = Should.Throw<ModelValidationException>(() => KindMap.Parse(json));

        // Assert
        exception.Errors.Count.ShouldBe(1);
        exception.Errors[0].JsonPath.ShouldBe("$.byFile.lab-results");
        exception.Errors[0].Message.ShouldContain("'LabResult'");
        exception.Errors[0].Message.ShouldContain("LabObservation");
    }

    [Fact]
    public void GivenUnknownKindNameInByProfile_WhenParsed_ThenErrorAtBracketedProfilePath()
    {
        // Arrange
        byte[] json = Utf8($$$"""{"byProfile":{"{{{LabProfile}}}":"labObservation"}}""");

        // Act
        var exception = Should.Throw<ModelValidationException>(() => KindMap.Parse(json));

        // Assert
        exception.Errors.Select(error => error.JsonPath).ShouldBe([$"$.byProfile['{LabProfile}']"]);
    }

    [Fact]
    public void GivenSeveralProblems_WhenParsed_ThenEveryProblemReported()
    {
        // Arrange
        byte[] json = Utf8("""{"byKind":{},"byFile":{"a":"Nope","b":7,"c":"Patient"},"byProfile":[]}""");

        // Act
        var exception = Should.Throw<ModelValidationException>(() => KindMap.Parse(json));

        // Assert
        exception.Errors.Select(error => error.JsonPath).ShouldBe(["$.byKind", "$.byFile.a", "$.byFile.b", "$.byProfile"]);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"byFile":{"a":"Patient","a":"Patient"}}""")]
    [InlineData("""{"byFile":{"":"Patient"}}""")]
    [InlineData("""{"byFile":{},"byFile":{}}""")]
    public void GivenMalformedDocument_WhenParsed_ThenModelValidationException(string json) =>
        Should.Throw<ModelValidationException>(() => KindMap.Parse(Utf8(json)));

    [Fact]
    public void GivenProfileAndFileBothMapped_WhenResolved_ThenProfileWins()
    {
        // Arrange
        KindMap map = KindMap.Parse(Utf8($$$"""
            {"byProfile":{"{{{LabProfile}}}":"LabObservation"},"byFile":{"observations":"IcuChartObservation"}}
            """));

        // Act
        bool resolved = map.TryResolve("Observation", LabProfile, "observations", out ResourceKind kind);

        // Assert
        resolved.ShouldBeTrue();
        kind.ShouldBe(ResourceKind.LabObservation);
    }

    [Fact]
    public void GivenUnmappedProfile_WhenResolved_ThenFileStemUsed()
    {
        // Arrange
        KindMap map = KindMap.Parse(Utf8("""{"byFile":{"observations":"IcuChartObservation"}}"""));

        // Act
        bool resolved = map.TryResolve("Observation", "http://example.org/other", "observations", out ResourceKind kind);

        // Assert
        resolved.ShouldBeTrue();
        kind.ShouldBe(ResourceKind.IcuChartObservation);
    }

    [Theory]
    [InlineData("Observation", "Observations")]
    [InlineData("Observation", null)]
    [InlineData("Patient", "observations")]
    public void GivenStemCaseOrResourceTypeMismatch_WhenResolved_ThenUnresolved(string resourceType, string? stem)
    {
        // Arrange
        KindMap map = KindMap.Parse(Utf8("""{"byFile":{"observations":"IcuChartObservation"}}"""));

        // Act
        bool resolved = map.TryResolve(resourceType, profile: null, stem, out _);

        // Assert
        resolved.ShouldBeFalse();
    }

    [Fact]
    public void GivenProfileMappedToKindOfAnotherResourceType_WhenResolved_ThenFallsBackToFileStem()
    {
        // Arrange
        KindMap map = KindMap.Parse(Utf8($$$"""
            {"byProfile":{"{{{LabProfile}}}":"LabObservation"},"byFile":{"patients":"Patient"}}
            """));

        // Act
        bool resolved = map.TryResolve("Patient", LabProfile, "patients", out ResourceKind kind);

        // Assert
        resolved.ShouldBeTrue();
        kind.ShouldBe(ResourceKind.Patient);
    }

    [Fact]
    public void GivenEmptyMap_WhenResolved_ThenUnresolved() =>
        KindMap.Parse(Utf8("{}")).TryResolve("Patient", LabProfile, "patients", out _).ShouldBeFalse();

    [Fact]
    public void GivenEngineModel_WhenEngineMapBuilt_ThenEveryKindResolvesFromItsOwnProfile()
    {
        // Arrange
        EffectiveModel model = ModelLoader.LoadDefault();
        var shapes = CohortShapes.FromCanonicals(model.Model.Canonicals);

        // Act
        KindMap map = KindMap.ForEngine(model);

        // Assert
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            map.TryResolve(info.ResourceType, shapes.ProfileOf(info.Kind), sourceFileStem: null, out ResourceKind kind)
                .ShouldBeTrue(info.Name);
            kind.ShouldBe(info.Kind);
        }
    }

    [Fact]
    public void GivenModelWhereTwoKindsShareAProfile_WhenEngineMapBuilt_ThenModelValidationException()
    {
        // Arrange
        EffectiveModel model = EngineRuns.Patched("""
            {"canonicals":{"hospitalEncounterProfile":"http://example.org/shared","edEncounterProfile":"http://example.org/shared"}}
            """);

        // Act
        var exception = Should.Throw<ModelValidationException>(() => KindMap.ForEngine(model));

        // Assert
        exception.Errors[0].JsonPath.ShouldBe("$.canonicals");
        exception.Errors[0].Message.ShouldContain("HospitalEncounter");
        exception.Errors[0].Message.ShouldContain("EdEncounter");
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
}
