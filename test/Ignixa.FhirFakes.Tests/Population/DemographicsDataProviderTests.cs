// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Shouldly;
using Ignixa.FhirFakes.Builders.Profiles;
using Ignixa.FhirFakes.Population;
using Xunit;

namespace Ignixa.FhirFakes.Tests.Population;

/// <summary>
/// Tests for DemographicsDataProvider.SampleZipCode across all PostalCodeFormat shapes.
/// </summary>
public class DemographicsDataProviderTests
{
    private static CityDemographics MakeCity(string zipCodePrefix, PostalCodeFormat format) =>
        new(
            Name: "Testville",
            State: "Test State",
            Country: "XX",
            Population: 1000,
            AgeGroupDistribution: new() { ["0-17"] = 1.0 },
            MaleRatio: 0.5,
            ZipCodePrefix: zipCodePrefix,
            AreaCodes: ["000"],
            PostalCodeFormat: format);

    [Fact]
    public void GivenNumericSuffixFormat_WhenSamplingZipCode_ThenAppendsTwoDigitSuffix()
    {
        // Arrange
        var provider = DemographicsDataProvider.CreateDefault();
        var city = MakeCity("021", PostalCodeFormat.NumericSuffix);
        var randomizer = new Bogus.Randomizer();

        // Act
        var zipCode = provider.SampleZipCode(city, randomizer);

        // Assert
        zipCode.ShouldMatch("^021\\d{2}$");
    }

    [Fact]
    public void GivenFixedNumericFormat_WhenSamplingZipCode_ThenReturnsPrefixUnchanged()
    {
        // Arrange
        var provider = DemographicsDataProvider.CreateDefault();
        var city = MakeCity("3000", PostalCodeFormat.FixedNumeric);
        var randomizer = new Bogus.Randomizer();

        // Act
        var zipCode = provider.SampleZipCode(city, randomizer);

        // Assert
        zipCode.ShouldBe("3000");
    }

    [Fact]
    public void GivenDutchAlphaNumericFormat_WhenSamplingZipCode_ThenReturnsFourDigitsSpaceTwoLetters()
    {
        // Arrange
        var provider = DemographicsDataProvider.CreateDefault();
        var city = MakeCity("1011", PostalCodeFormat.DutchAlphaNumeric);
        var randomizer = new Bogus.Randomizer();

        // Act
        var zipCode = provider.SampleZipCode(city, randomizer);

        // Assert
        zipCode.ShouldMatch("^1011 [A-Z]{2}$");
    }

    [Fact]
    public void GivenUKAlphaNumericFormat_WhenSamplingZipCode_ThenReturnsOutwardCodeSpaceDigitTwoLetters()
    {
        // Arrange
        var provider = DemographicsDataProvider.CreateDefault();
        var city = MakeCity("SW1A", PostalCodeFormat.UKAlphaNumeric);
        var randomizer = new Bogus.Randomizer();

        // Act
        var zipCode = provider.SampleZipCode(city, randomizer);

        // Assert
        zipCode.ShouldMatch("^SW1A \\d[A-Z]{2}$");
    }

    [Fact]
    public void GivenUnsupportedPostalCodeFormat_WhenSamplingZipCode_ThenThrowsNotSupportedException()
    {
        // Arrange
        var provider = DemographicsDataProvider.CreateDefault();
        var city = MakeCity("XX", (PostalCodeFormat)99);
        var randomizer = new Bogus.Randomizer();

        // Act & Assert
        Should.Throw<NotSupportedException>(() => provider.SampleZipCode(city, randomizer));
    }

    [Fact]
    public void GivenSameSeed_WhenSamplingZipCodeTwice_ThenReturnsSameValue()
    {
        // Arrange
        var provider = DemographicsDataProvider.CreateDefault();
        var city = MakeCity("SW1A", PostalCodeFormat.UKAlphaNumeric);

        // Act
        var first = provider.SampleZipCode(city, new Bogus.Randomizer(42));
        var second = provider.SampleZipCode(city, new Bogus.Randomizer(42));

        // Assert
        first.ShouldBe(second);
    }

    [Theory]
    [InlineData("Melbourne")]
    [InlineData("Sydney")]
    public void GivenAustralianKnownCity_WhenSamplingZipCode_ThenReturnsExactFourDigitPostcode(string cityName)
    {
        // Arrange
        var provider = DemographicsDataProvider.CreateDefault();
        var city = provider.Cities.First(c => c.Name == cityName);
        var randomizer = new Bogus.Randomizer();

        // Act
        var zipCode = provider.SampleZipCode(city, randomizer);

        // Assert
        zipCode.ShouldBe(city.ZipCodePrefix);
        zipCode.Length.ShouldBe(4);
    }

    [Fact]
    public void GivenAmsterdam_WhenSamplingZipCode_ThenReturnsFourDigitsSpaceTwoLetters()
    {
        // Arrange
        var provider = DemographicsDataProvider.CreateDefault();
        var city = provider.Cities.First(c => c.Name == "Amsterdam");
        var randomizer = new Bogus.Randomizer();

        // Act
        var zipCode = provider.SampleZipCode(city, randomizer);

        // Assert
        zipCode.ShouldMatch("^1011 [A-Z]{2}$");
    }

    [Fact]
    public void GivenLondon_WhenSamplingZipCode_ThenReturnsOutwardCodeSpaceDigitTwoLetters()
    {
        // Arrange
        var provider = DemographicsDataProvider.CreateDefault();
        var city = provider.Cities.First(c => c.Name == "London");
        var randomizer = new Bogus.Randomizer();

        // Act
        var zipCode = provider.SampleZipCode(city, randomizer);

        // Assert
        zipCode.ShouldMatch("^SW1A \\d[A-Z]{2}$");
    }

    [Fact]
    public void GivenLondon_WhenReadingEthnicCategoryDistribution_ThenProbabilitiesSumToOne()
    {
        // Arrange
        var city = KnownCities.London;

        // Act
        city.Attributes.TryGetValue(UKCorePatientProfile.EthnicCategoryDistributionKey, out var raw).ShouldBeTrue();
        var distribution = raw.ShouldBeOfType<Dictionary<string, double>>();

        // Assert
        distribution.Values.Sum().ShouldBe(1.0, 0.001);
    }

    [Fact]
    public void GivenWeightsSummingPastOne_WhenSamplingFromDistribution_ThenKeysPastCumulativeOneAreNeverPicked()
    {
        // Arrange: weights are cumulative and not normalized, so the first key covers every draw
        var distribution = new Dictionary<string, double> { ["a"] = 2.0, ["b"] = 2.0 };

        // Act
        var picks = Enumerable.Range(0, 50)
            .Select(seed => DemographicsDataProvider.SampleFromDistribution(distribution, new Bogus.Randomizer(seed), fallback: "z"))
            .ToList();

        // Assert
        picks.ShouldAllBe(pick => pick == "a");
    }

    [Fact]
    public void GivenDrawPastWeightTotal_WhenSamplingFromDistribution_ThenReturnsTheFallback()
    {
        // Arrange: seed 0 draws ~0.726, past the 0.1 total
        var distribution = new Dictionary<string, double> { ["a"] = 0.05, ["b"] = 0.05 };

        // Act
        var pick = DemographicsDataProvider.SampleFromDistribution(distribution, new Bogus.Randomizer(0), fallback: "z");

        // Assert
        pick.ShouldBe("z");
    }

    [Fact]
    public void GivenAgeDistributionNotSummingToOne_WhenSamplingAge_ThenFallsBackToLastAgeGroup()
    {
        // Arrange: seed 0 draws ~0.726, past the 0.1 total, so the last group (65+) is used
        var city = MakeCity("021", PostalCodeFormat.NumericSuffix) with
        {
            AgeGroupDistribution = new() { ["0-17"] = 0.05, ["65+"] = 0.05 },
        };

        // Act
        var age = DemographicsDataProvider.CreateDefault().SampleAge(city, new Bogus.Randomizer(0));

        // Assert
        age.ShouldBeInRange(65, 89);
    }

    [Fact]
    public void GivenIndigenousDistributionNotSummingToOne_WhenSamplingProfileAttributes_ThenFallsBackToLastKey()
    {
        // Arrange: seed 0 draws ~0.726, past the 0.1 total
        var city = new CityDemographics(
            Name: "Testville",
            State: "Test State",
            Country: "AU",
            Population: 1000,
            AgeGroupDistribution: new() { ["18-44"] = 1.0 },
            MaleRatio: 0.5,
            ZipCodePrefix: "3000",
            AreaCodes: ["03"],
            Attributes: new Dictionary<string, object>
            {
                [AUBasePatientProfile.IndigenousStatusDistributionKey] = new Dictionary<string, double> { ["1"] = 0.05, ["4"] = 0.05 },
            });

        // Act
        var attributes = AUBasePatientProfile.Instance.SampleProfileAttributes(city, new Bogus.Randomizer(0));

        // Assert
        attributes[AUBasePatientProfile.IndigenousStatusAttribute].ShouldBe("4");
    }

    [Fact]
    public void GivenEthnicityDistributionNotSummingToOne_WhenSamplingProfileAttributes_ThenFallsBackToFirstKey()
    {
        // Arrange: seed 0 draws ~0.726, past the 0.1 total
        var city = new CityDemographics(
            Name: "Testville",
            State: "Test State",
            Country: "US",
            Population: 1000,
            AgeGroupDistribution: new() { ["18-44"] = 1.0 },
            MaleRatio: 0.5,
            ZipCodePrefix: "021",
            AreaCodes: ["617"],
            Attributes: new Dictionary<string, object>
            {
                [USCorePatientProfile.EthnicityDistributionKey] = new Dictionary<string, double>
                {
                    [USCorePatientProfile.Race.Asian] = 0.05,
                    [USCorePatientProfile.Race.Black] = 0.05,
                },
            });

        // Act
        var attributes = USCorePatientProfile.Instance.SampleProfileAttributes(city, new Bogus.Randomizer(0));

        // Assert
        attributes[USCorePatientProfile.UsCoreRaceAttribute].ShouldBe(USCorePatientProfile.Race.Asian);
    }
}