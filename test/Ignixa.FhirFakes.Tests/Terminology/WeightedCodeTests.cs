// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Scenarios.Codes;
using Ignixa.FhirFakes.Terminology;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Terminology;

public class WeightedCodeTests
{
    [Fact]
    public void GivenNullCode_WhenConstructed_ThenThrows() =>
        Should.Throw<ArgumentNullException>(() => new WeightedCode(null!, 1)).ParamName.ShouldBe("Code");

    [Theory]
    [InlineData(-0.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void GivenInvalidWeight_WhenConstructed_ThenThrows(double weight) =>
        Should.Throw<ArgumentException>(() => new WeightedCode(UsCoreDemographics.White, weight)).Message.ShouldStartWith("The weight must be finite and at least 0.");

    [Fact]
    public void GivenValidWeightedCode_WhenWithInvalidValues_ThenThrows()
    {
        // Arrange
        var weighted = new WeightedCode(UsCoreDemographics.White, 1);

        // Act / Assert
        Should.Throw<ArgumentException>(() => weighted with { Weight = -1 }).ParamName.ShouldBe("Weight");
        Should.Throw<ArgumentNullException>(() => weighted with { Code = null! }).ParamName.ShouldBe("Code");
    }

    [Fact]
    public void GivenValidValues_WhenConstructedCopiedAndDeconstructed_ThenRecordShapeKept()
    {
        // Arrange
        var weighted = new WeightedCode(UsCoreDemographics.White, 0.25);

        // Act
        WeightedCode copy = weighted with { Weight = 0 };
        (FhirCode code, double weight) = copy;

        // Assert
        code.ShouldBe(UsCoreDemographics.White);
        weight.ShouldBe(0);
        copy.ShouldNotBe(weighted);
        (weighted with { }).ShouldBe(weighted);
    }

    [Fact]
    public void GivenCodesDifferingOnlyInDisplay_WhenCompared_ThenEqualWithEqualHashes()
    {
        // Arrange
        var first = new WeightedCode(new FhirCode("urn:example:codes", "a", "Alpha"), 0.5);
        var second = new WeightedCode(new FhirCode("urn:example:codes", "a", "Another display"), 0.5);

        // Act / Assert
        first.ShouldBe(second);
        first.GetHashCode().ShouldBe(second.GetHashCode());
    }

    [Theory]
    [InlineData("urn:example:other", "a", 0.5)]
    [InlineData("urn:example:codes", "b", 0.5)]
    [InlineData("urn:example:codes", "a", 0.25)]
    public void GivenSystemCodeOrWeightDiffering_WhenCompared_ThenNotEqual(string system, string code, double weight) =>
        new WeightedCode(new FhirCode(system, code, "Alpha"), weight).ShouldNotBe(new WeightedCode(new FhirCode("urn:example:codes", "a", "Alpha"), 0.5));
}

