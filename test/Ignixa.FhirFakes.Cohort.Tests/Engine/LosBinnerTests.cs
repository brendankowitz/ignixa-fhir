// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

public class LosBinnerTests
{
    [Theory]
    [InlineData(0.0, "short")]
    [InlineData(1.999999, "short")]
    [InlineData(2.0, "medium")]
    [InlineData(6.999999, "medium")]
    [InlineData(7.0, "long")]
    [InlineData(1000.0, "long")]
    public void GivenDefaultBins_WhenBinned_ThenUpperBoundIsExclusive(double losDays, string expected) =>
        new LosBinner(ModelLoader.LoadDefault().Model.Topology.LosBins).Bin(losDays).ShouldBe(expected);

    [Theory]
    [InlineData(0.5, "z-first")]
    [InlineData(1.0, "m-second")]
    [InlineData(3.0, "a-open")]
    public void GivenBinNamesOutOfBoundOrder_WhenBinned_ThenOrderedByBoundWithOpenBinLast(double losDays, string expected)
    {
        // Arrange
        var bins = new Dictionary<string, LosBin>
        {
            ["a-open"] = new LosBin(),
            ["m-second"] = new LosBin { UpperDays = 3 },
            ["z-first"] = new LosBin { UpperDays = 1 },
        };

        // Act / Assert
        new LosBinner(bins).Bin(losDays).ShouldBe(expected);
    }
}
