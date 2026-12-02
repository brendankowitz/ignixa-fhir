// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Builders.Profiles;
using Ignixa.FhirFakes.Terminology;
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

    private static JsonObject Extension(string url, Dictionary<string, object> attributes) =>
        USCorePatientProfile.Instance.BuildExtensions(attributes, bmi: null).Single(e => e["url"]!.GetValue<string>() == url);
}
