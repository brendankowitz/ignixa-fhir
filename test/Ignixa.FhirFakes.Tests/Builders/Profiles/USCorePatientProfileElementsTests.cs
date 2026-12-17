// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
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

    [Theory]
    [InlineData("1980")]
    [InlineData("1980-03")]
    public void GivenAdultWithPartialBirthDate_WhenElementsApplied_ThenMaritalStatusRecorded(string birthDate)
    {
        // Arrange
        var patient = new JsonObject { ["gender"] = "male", ["birthDate"] = birthDate };

        // Act
        USCorePatientProfile.Instance.ApplyElements(patient, Context());

        // Assert
        patient["maritalStatus"].ShouldNotBeNull();
    }

    [Theory]
    [InlineData("1980-01-01junk")]
    [InlineData("80")]
    public void GivenMalformedBirthDate_WhenElementsApplied_ThenThrows(string birthDate) =>
        Should.Throw<ArgumentException>(() =>
            USCorePatientProfile.Instance.ApplyElements(new JsonObject { ["gender"] = "male", ["birthDate"] = birthDate }, Context()));

    [Fact]
    public void GivenNonArrayExtension_WhenElementsApplied_ThenThrowsWithoutChangingPatient()
    {
        // Arrange
        var patient = new JsonObject { ["gender"] = "male", ["extension"] = new JsonObject() };

        // Act and Assert
        Should.Throw<ArgumentException>(() => USCorePatientProfile.Instance.ApplyElements(patient, Context()));
        patient["extension"].ShouldBeOfType<JsonObject>();
    }

    [Fact]
    public void GivenNullExtension_WhenElementsApplied_ThenThrows() =>
        Should.Throw<ArgumentException>(() =>
            USCorePatientProfile.Instance.ApplyElements(new JsonObject { ["gender"] = "male", ["extension"] = null }, Context()));

    [Fact]
    public void GivenNullExtensionEntry_WhenElementsApplied_ThenThrowsWithoutChangingPatient()
    {
        // Arrange
        var patient = new JsonObject { ["gender"] = "male", ["extension"] = new JsonArray { null } };

        // Act and Assert
        Should.Throw<ArgumentException>(() => USCorePatientProfile.Instance.ApplyElements(patient, Context()));
        patient["extension"]!.AsArray().Count.ShouldBe(1);
        patient["communication"].ShouldBeNull();
    }

    [Fact]
    public void GivenNullBirthDate_WhenElementsApplied_ThenThrows() =>
        Should.Throw<ArgumentException>(() =>
            USCorePatientProfile.Instance.ApplyElements(new JsonObject { ["gender"] = "male", ["birthDate"] = null }, Context()));

    [Fact]
    public void GivenMalformedBirthDateAndExistingMaritalStatus_WhenElementsApplied_ThenThrowsWithoutChangingPatient()
    {
        // Arrange
        var patient = new JsonObject { ["gender"] = "male", ["birthDate"] = "bad", ["maritalStatus"] = new JsonObject() };

        // Act and Assert
        Should.Throw<ArgumentException>(() => USCorePatientProfile.Instance.ApplyElements(patient, Context()));
        patient["extension"].ShouldBeNull();
        patient["communication"].ShouldBeNull();
    }

    [Fact]
    public void GivenNonGregorianCurrentCulture_WhenAdultBuilt_ThenBirthDateIsGregorianAndMaritalStatusRecorded()
    {
        // Arrange
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("th-TH");
        JsonObject patient;
        try
        {
            // Act
            patient = Build(age: 40, female: true, seed: 7);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }

        // Assert
        patient["birthDate"]!.GetValue<string>().ShouldStartWith("198");
        patient["maritalStatus"].ShouldNotBeNull();
    }

    [Theory]
    [InlineData("9999")]
    [InlineData("9999-12")]
    [InlineData("9999-12-31")]
    [InlineData("2030-06-15")]
    public void GivenBirthDateAfterToday_WhenElementsApplied_ThenNotAdultAndNoThrow(string birthDate)
    {
        // Arrange
        var patient = new JsonObject { ["gender"] = "male", ["birthDate"] = birthDate };

        // Act
        USCorePatientProfile.Instance.ApplyElements(patient, Context());

        // Assert
        patient["maritalStatus"].ShouldBeNull();
        patient["communication"].ShouldNotBeNull();
    }

    [Fact]
    public void GivenFarFutureClockAndBirthNearCalendarEnd_WhenElementsApplied_ThenNotAdultAndNoThrow()
    {
        // Arrange: the birth is before today, but its 18th birthday lies past 9999-12-31
        var patient = new JsonObject { ["gender"] = "male", ["birthDate"] = "9990-01-01" };
        var context = new PatientProfileContext(new Dictionary<string, object>(), new Bogus.Randomizer(1), new DateTimeOffset(9999, 6, 1, 0, 0, 0, TimeSpan.Zero));

        // Act
        USCorePatientProfile.Instance.ApplyElements(patient, context);

        // Assert
        patient["maritalStatus"].ShouldBeNull();
    }

    [Fact]
    public void GivenPatientWithoutBirthDate_WhenElementsApplied_ThenTreatedAsNotAdult()
    {
        // Arrange
        var patient = new JsonObject { ["gender"] = "female" };

        // Act
        USCorePatientProfile.Instance.ApplyElements(patient, Context());

        // Assert
        patient["maritalStatus"].ShouldBeNull();
    }

    private static PatientProfileContext Context() =>
        new(new Dictionary<string, object>(), new Bogus.Randomizer(1), new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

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
