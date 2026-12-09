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
}
