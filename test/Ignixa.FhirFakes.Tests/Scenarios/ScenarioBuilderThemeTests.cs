// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Scenarios;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Scenarios;

public class ScenarioBuilderThemeTests
{
    [Fact]
    public void GivenUndefinedClinicalDomain_WhenSettingTheme_ThenThrowsArgumentOutOfRange()
    {
        // Arrange
        var builder = new ScenarioBuilder(new R4CoreSchemaProvider());

        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() => builder.WithTheme((ClinicalDomain)999)).ParamName.ShouldBe("theme");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ClinicalDomain.Unspecified)]
    [InlineData(ClinicalDomain.Cardiology)]
    public void GivenNullOrDefinedClinicalDomain_WhenSettingTheme_ThenBuilderIsReturned(ClinicalDomain? theme)
    {
        // Arrange
        var builder = new ScenarioBuilder(new R4CoreSchemaProvider());

        // Act & Assert
        builder.WithTheme(theme).ShouldBeSameAs(builder);
    }
}
