// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.DataQuality;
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
}
