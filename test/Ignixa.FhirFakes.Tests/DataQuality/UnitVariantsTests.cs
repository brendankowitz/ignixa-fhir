// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.DataQuality;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.DataQuality;

public class UnitVariantsTests
{
    [Theory]
    [InlineData("ng/mL", new[] { "NG/ML", "ng/ml" })]
    [InlineData("MEQ", new[] { "meq" })]
    [InlineData("10*9/L", new[] { "10*9/l" })]
    [InlineData("1", new string[0])]
    public void GivenUnauthoredUnit_WhenVariantsRead_ThenCaseVariants(string unit, string[] expected) =>
        UnitVariants.Of(unit).ShouldBe(expected);

    [Fact]
    public void GivenAuthoredUnit_WhenVariantsRead_ThenAuthoredSpellingsInFixedOrder() =>
        UnitVariants.Of("g/dL").ShouldBe(["G/DL", "g/dl", "gm/dL"]);

    [Theory]
    [InlineData("gm/dL", "g/dL", true)]
    [InlineData("NG/ML", "ng/mL", true)]
    [InlineData("g/dL", "g/dL", false)]
    [InlineData("mg/dL", "g/dL", false)]
    public void GivenText_WhenComparedWithUnit_ThenVariantOnlyWhenAnotherSpelling(string text, string unit, bool expected) =>
        UnitVariants.IsVariantOf(text, unit).ShouldBe(expected);
}
