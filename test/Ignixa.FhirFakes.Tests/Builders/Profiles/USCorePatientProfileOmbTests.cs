// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Builders;
using Ignixa.FhirFakes.Builders.Profiles;
using Ignixa.FhirFakes.Population;
using Ignixa.FhirFakes.Terminology;
using Ignixa.Serialization.TestSupport;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Builders.Profiles;

public class USCorePatientProfileOmbTests
{
    [Theory]
    [InlineData(USCorePatientProfile.Race.White, "2106-3")]
    [InlineData(USCorePatientProfile.Race.Black, "2054-5")]
    [InlineData(USCorePatientProfile.Race.AsianKorean, "2028-9")]
    [InlineData(USCorePatientProfile.Race.NativeAmerican, "1002-5")]
    [InlineData(USCorePatientProfile.Race.PacificIslander, "2076-8")]
    public void GivenMappableRace_WhenExtensionsBuilt_ThenOmbCategoryCodingPrecedesText(string race, string expectedCode)
    {
        // Act
        JsonObject extension = Extension(UsCoreUrls.RaceExtension, new() { [USCorePatientProfile.UsCoreRaceAttribute] = race });

        // Assert
        JsonArray parts = extension["extension"]!.AsArray();
        parts.Count.ShouldBe(2);
        parts[0]!["url"]!.GetValue<string>().ShouldBe("ombCategory");
        parts[0]!["valueCoding"]!["system"]!.GetValue<string>().ShouldBe(CodeSystems.CdcRaceAndEthnicity);
        parts[0]!["valueCoding"]!["code"]!.GetValue<string>().ShouldBe(expectedCode);
        parts[1]!["url"]!.GetValue<string>().ShouldBe("text");
        parts[1]!["valueString"]!.GetValue<string>().ShouldBe(race);
    }

    [Theory]
    [InlineData(USCorePatientProfile.Race.Hispanic)]
    [InlineData(USCorePatientProfile.Race.Arab)]
    [InlineData(USCorePatientProfile.Race.Other)]
    public void GivenRaceWithoutOmbCategory_WhenExtensionsBuilt_ThenTextOnly(string race)
    {
        // Act
        JsonObject extension = Extension(UsCoreUrls.RaceExtension, new() { [USCorePatientProfile.UsCoreRaceAttribute] = race });

        // Assert
        JsonArray parts = extension["extension"]!.AsArray();
        parts.Count.ShouldBe(1);
        parts[0]!["url"]!.GetValue<string>().ShouldBe("text");
    }

    [Theory]
    [InlineData("White", "2106-3")]
    [InlineData("Black or African American", "2054-5")]
    [InlineData("Asian", "2028-9")]
    [InlineData("American Indian or Alaska Native", "1002-5")]
    [InlineData("Native Hawaiian or Other Pacific Islander", "2076-8")]
    public void GivenOfficialOmbRaceDisplay_WhenExtensionsBuilt_ThenOmbCategoryCodingRecorded(string race, string expectedCode)
    {
        // Act
        JsonObject extension = Extension(UsCoreUrls.RaceExtension, new() { [USCorePatientProfile.UsCoreRaceAttribute] = race });

        // Assert
        JsonArray parts = extension["extension"]!.AsArray();
        parts[0]!["url"]!.GetValue<string>().ShouldBe("ombCategory");
        parts[0]!["valueCoding"]!["code"]!.GetValue<string>().ShouldBe(expectedCode);
        parts[1]!["valueString"]!.GetValue<string>().ShouldBe(race);
    }

    [Fact]
    public void GivenOfficialDisplayConstant_WhenMappingRace_ThenMapsToItsCategory() =>
        USCorePatientProfile.OmbRaceCategory(UsCoreDemographics.BlackOrAfricanAmerican.Display).ShouldBe(UsCoreDemographics.BlackOrAfricanAmerican);

    [Fact]
    public void GivenHispanicOrigin_WhenExtensionsBuilt_ThenEthnicityOmbCategory()
    {
        // Act
        JsonObject extension = Extension(
            UsCoreUrls.EthnicityExtension,
            new()
            {
                [USCorePatientProfile.UsCoreRaceAttribute] = USCorePatientProfile.Race.White,
                [USCorePatientProfile.UsCoreEthnicityAttribute] = USCorePatientProfile.Ethnicity.HispanicOrLatino,
            });

        // Assert
        extension["extension"]![0]!["valueCoding"]!["code"]!.GetValue<string>().ShouldBe("2135-2");
    }

    [Fact]
    public void GivenHispanicRaceLabelWithoutEthnicity_WhenExtensionsBuilt_ThenEthnicityIsHispanicOrLatino()
    {
        // Act
        JsonObject extension = Extension(
            UsCoreUrls.EthnicityExtension,
            new() { [USCorePatientProfile.UsCoreRaceAttribute] = USCorePatientProfile.Race.Hispanic });

        // Assert
        JsonArray parts = extension["extension"]!.AsArray();
        parts[0]!["url"]!.GetValue<string>().ShouldBe("ombCategory");
        parts[0]!["valueCoding"]!["code"]!.GetValue<string>().ShouldBe("2135-2");
        parts[1]!["valueString"]!.GetValue<string>().ShouldBe(USCorePatientProfile.Ethnicity.HispanicOrLatino);
    }

    [Fact]
    public void GivenHispanicRaceLabelWithExplicitEthnicity_WhenExtensionsBuilt_ThenTheExplicitEthnicityIsKept()
    {
        // Act
        JsonObject extension = Extension(
            UsCoreUrls.EthnicityExtension,
            new()
            {
                [USCorePatientProfile.UsCoreRaceAttribute] = USCorePatientProfile.Race.Hispanic,
                [USCorePatientProfile.UsCoreEthnicityAttribute] = USCorePatientProfile.Ethnicity.NotHispanicOrLatino,
            });

        // Assert
        extension["extension"]![0]!["valueCoding"]!["code"]!.GetValue<string>().ShouldBe("2186-5");
    }

    [Fact]
    public void GivenOtherRaceLabelWithoutEthnicity_WhenExtensionsBuilt_ThenNoEthnicityExtension() =>
        USCorePatientProfile.Instance
            .BuildExtensions(new Dictionary<string, object> { [USCorePatientProfile.UsCoreRaceAttribute] = USCorePatientProfile.Race.White }, bmi: null)
            .ShouldNotContain(extension => extension["url"]!.GetValue<string>() == UsCoreUrls.EthnicityExtension);

    [Fact]
    public void GivenCitySampledPatients_WhenBuilt_ThenExactlyTheHispanicOnesCarryACodedEthnicity()
    {
        // Arrange
        var schema = new R4CoreSchemaProvider();

        // Act
        (string Race, string? Ethnicity)[] patients =
        [
            .. Enumerable.Range(0, 40).Select(seed =>
            {
                PatientBuilder builder = PatientBuilderFactory.Create(schema, seed).FromCity(KnownCities.LosAngeles);
                JsonArray extensions = builder.Build().MutableNode()["extension"]!.AsArray();
                string? ethnicity = extensions
                    .SingleOrDefault(extension => extension!["url"]!.GetValue<string>() == UsCoreUrls.EthnicityExtension)
                    ?["extension"]![0]!["valueCoding"]!["code"]!.GetValue<string>();
                return ((string)builder.ProfileAttributes[USCorePatientProfile.UsCoreRaceAttribute], ethnicity);
            }),
        ];

        // Assert
        patients.ShouldContain(patient => patient.Race == USCorePatientProfile.Race.Hispanic);
        patients.ShouldAllBe(patient => patient.Ethnicity == (patient.Race == USCorePatientProfile.Race.Hispanic ? "2135-2" : null));
    }

    private static JsonObject Extension(string url, Dictionary<string, object> attributes) =>
        USCorePatientProfile.Instance.BuildExtensions(attributes, bmi: null).Single(e => e["url"]!.GetValue<string>() == url);
}
