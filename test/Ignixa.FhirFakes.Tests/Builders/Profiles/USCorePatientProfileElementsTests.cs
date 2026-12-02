// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.Builders;
using Ignixa.FhirFakes.Builders.Profiles;
using Ignixa.FhirFakes.Terminology;
using Ignixa.Serialization;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Builders.Profiles;

public class USCorePatientProfileElementsTests
{
    private static readonly IFhirSchemaProvider Schema = new R4CoreSchemaProvider();

    [Fact]
    public void GivenAdultUsCorePatient_WhenBuilt_ThenBirthSexMaritalStatusAndLanguageRecorded()
    {
        // Act
        JsonObject patient = Build(age: 40, female: true, seed: 7);

        // Assert
        Extension(patient, UsCoreUrls.BirthSexExtension)!["valueCode"]!.GetValue<string>().ShouldBe("F");
        patient["maritalStatus"]!["coding"]![0]!["system"]!.GetValue<string>().ShouldBe(CodeSystems.V3MaritalStatus);
        patient["communication"]![0]!["language"]!["coding"]![0]!["system"]!.GetValue<string>().ShouldBe(CodeSystems.Bcp47);
    }

    [Fact]
    public void GivenChildUsCorePatient_WhenBuilt_ThenNoMaritalStatus()
    {
        // Act
        JsonObject patient = Build(age: 8, female: false, seed: 7);

        // Assert
        patient["maritalStatus"].ShouldBeNull();
        Extension(patient, UsCoreUrls.BirthSexExtension)!["valueCode"]!.GetValue<string>().ShouldBe("M");
    }

    [Fact]
    public void GivenSameSeed_WhenBuiltTwice_ThenSameElements()
    {
        // Act
        JsonObject first = Build(age: 50, female: true, seed: 11);
        JsonObject second = Build(age: 50, female: true, seed: 11);

        // Assert
        second["maritalStatus"]!.ToJsonString().ShouldBe(first["maritalStatus"]!.ToJsonString());
        second["communication"]!.ToJsonString().ShouldBe(first["communication"]!.ToJsonString());
    }

    [Fact]
    public void GivenDefaultProfile_WhenBuilt_ThenNoUsCoreElements()
    {
        // Act
        JsonObject patient = Parse(PatientBuilderFactory.Create(Schema, 7).WithAge(40).Build().SerializeToString());

        // Assert
        patient["maritalStatus"].ShouldBeNull();
        patient["communication"].ShouldBeNull();
    }

    private static JsonObject Build(int age, bool female, int seed) =>
        Parse(PatientBuilderFactory.Create(Schema, seed)
            .WithProfile(USCorePatientProfile.Instance)
            .WithAge(age)
            .WithGender(g => female ? g.Female : g.Male)
            .Build()
            .SerializeToString());

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    private static JsonNode? Extension(JsonObject patient, string url) =>
        patient["extension"]?.AsArray().FirstOrDefault(e => e?["url"]?.GetValue<string>() == url);
}
