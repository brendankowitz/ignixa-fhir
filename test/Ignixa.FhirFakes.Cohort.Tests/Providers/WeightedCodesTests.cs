// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.Terminology;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Providers;

public class WeightedCodesTests
{
    [Fact]
    public void GivenCodeOfAnotherSystem_WhenTableBuilt_ThenThrowsNamingTableAndCode()
    {
        // Arrange
        WeightedCode[] weights = [new(UsCoreDemographics.Married, 1), new(UsCoreDemographics.English, 1)];

        // Act
        var exception = Should.Throw<ArgumentException>(() => WeightedCodes.Of("marital status", CodeSystems.V3MaritalStatus, weights));

        // Assert
        exception.Message.ShouldContain("'marital status'");
        exception.Message.ShouldContain("'en'");
        exception.Message.ShouldContain(CodeSystems.Bcp47);
    }

    [Fact]
    public void GivenCodesOfTheTableSystem_WhenTableBuilt_ThenCodesAndDisplaysKept()
    {
        // Act
        WeightedCodes table = WeightedCodes.Of("language", CodeSystems.Bcp47, [new(UsCoreDemographics.English, 1)]);

        // Assert
        table.Pick(0.5).ShouldBe(new CodedValue("en", "English"));
    }

    [Fact]
    public void GivenRepeatedCode_WhenTableBuilt_ThenThrowsNamingTableAndCode()
    {
        // Act
        var exception = Should.Throw<ArgumentException>(() => new WeightedCodes("hospital service", [("MED", "Medical", 1), ("SUR", "Surgical", 1), ("MED", "Medicine", 1)]));

        // Assert
        exception.ParamName.ShouldBe("entries");
        exception.Message.ShouldContain("'hospital service'");
        exception.Message.ShouldContain("'MED'");
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void GivenInvalidWeight_WhenTableBuilt_ThenThrowsNamingTableWithTheWeightErrorInside(double weight)
    {
        // Act
        var exception = Should.Throw<ArgumentException>(() => new WeightedCodes("ED admit source", [("gp", "GP", 1), ("mp", "MP", weight)]));

        // Assert
        exception.ParamName.ShouldBe("entries");
        exception.Message.ShouldContain("'ED admit source'");
        exception.InnerException.ShouldBeOfType<ArgumentException>().Message.ShouldContain("Weight 1");
    }

    [Fact]
    public void GivenWeightsSummingToZero_WhenTableBuilt_ThenThrowsNamingTableWithTheTotalErrorInside()
    {
        // Act
        var exception = Should.Throw<ArgumentException>(() => new WeightedCodes("ED admit source", [("gp", "GP", 0), ("mp", "MP", 0)]));

        // Assert
        exception.Message.ShouldContain("'ED admit source'");
        exception.InnerException.ShouldBeOfType<ArgumentException>().Message.ShouldContain("sum");
    }

    [Fact]
    public void GivenRepeatedCodeOfTheTableSystem_WhenTableBuiltFromWeightedCodes_ThenThrowsNamingTable()
    {
        // Arrange
        WeightedCode[] weights = [new(UsCoreDemographics.English, 1), new(UsCoreDemographics.English, 2)];

        // Act / Assert
        Should.Throw<ArgumentException>(() => WeightedCodes.Of("language", CodeSystems.Bcp47, weights)).Message.ShouldContain("'language'");
    }
}

