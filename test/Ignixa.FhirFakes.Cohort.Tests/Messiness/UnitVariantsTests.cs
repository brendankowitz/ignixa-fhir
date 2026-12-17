// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Messiness;

public class UnitVariantsTests
{
    [Fact]
    public void GivenEveryDefaultModelUnit_WhenVariantsRead_ThenNonEmptyDistinctAndDifferent()
    {
        // Arrange
        ItemsSection items = ModelLoader.LoadDefault().Model.Items;
        string[] units =
        [
            .. new[] { items.Lab, items.Chart, items.Output, items.EdTriage, items.EdVitalSigns }
                .SelectMany(catalog => catalog.Values.Select(item => item.Unit))
                .Distinct(StringComparer.Ordinal),
        ];

        // Act / Assert
        units.ShouldNotBeEmpty();
        foreach (string unit in units)
        {
            IReadOnlyList<string> variants = UnitVariants.Of(unit);
            variants.ShouldNotBeEmpty(unit);
            variants.ShouldAllBe(variant => variant.Length > 0 && variant != unit, unit);
            variants.ShouldBeUnique(unit);
        }
    }

    [Theory]
    [InlineData("ng/mL", new[] { "NG/ML", "ng/ml" })]
    [InlineData("MEQ", new[] { "meq" })]
    [InlineData("10*9/L", new[] { "10*9/l" })]
    [InlineData("1", new string[0])]
    public void GivenUnauthoredUnit_WhenVariantsRead_ThenCaseVariants(string unit, string[] expected) =>
        UnitVariants.Of(unit).ShouldBe(expected);
}
