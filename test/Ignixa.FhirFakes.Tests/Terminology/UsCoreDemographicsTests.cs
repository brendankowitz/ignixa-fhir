// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Terminology;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Terminology;

public class UsCoreDemographicsTests
{
    [Theory]
    [InlineData("female", "F")]
    [InlineData("male", "M")]
    [InlineData("other", "UNK")]
    [InlineData("unknown", "UNK")]
    [InlineData(null, "UNK")]
    public void GivenAdministrativeGender_WhenBirthSexOf_ThenMatchingCode(string? gender, string expected) =>
        UsCoreDemographics.BirthSexOf(gender).ShouldBe(expected);

    [Fact]
    public void GivenRaceWeights_WhenRead_ThenCoverExactlyTheOmbCategories() =>
        UsCoreDemographics.RaceWeights.Select(weight => weight.Code).ShouldBe(UsCoreDemographics.OmbRaceCategories);

    [Fact]
    public void GivenEthnicityWeights_WhenRead_ThenCoverExactlyTheOmbCategories() =>
        UsCoreDemographics.EthnicityWeights.Select(weight => weight.Code).ShouldBe(UsCoreDemographics.OmbEthnicityCategories);
}
