// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

/// <summary>
/// A density dial names a volume group: a root-event group whose children follow by chains, so thinning it never
/// orphans a resource. Resource kinds, encounters and specimens are not groups.
/// </summary>
public class DensityRuleTests
{
    private static readonly string[] VolumeGroupNames = [.. CohortJson.Options.GetTypeInfo(typeof(VolumesSection)).Properties
        .Where(p => p.PropertyType == typeof(VolumeGroup))
        .Select(p => p.Name)
        .Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData("hospital-encounter")]
    [InlineData("HospitalEncounter")]
    [InlineData("Patient")]
    [InlineData("Organization")]
    [InlineData("labSpecimen")]
    [InlineData("Chart")]
    [InlineData("maxResourcesPerPatient")]
    public void GivenDensityOnEncounterKind_WhenParsed_ThenRejectedWithValidList(string group)
    {
        // Act
        ModelError? error = ModelValidator.DensityGroupError(group);

        // Assert
        error.ShouldNotBeNull();
        error.JsonPath.ShouldBe(ModelPath.Property("$.volumes", group));
        error.Message.ShouldContain(string.Join(", ", VolumeGroupNames));
    }

    [Fact]
    public void GivenVolumesSection_WhenDensityGroupsListed_ThenExactlyItsVolumeGroups()
    {
        // Act / Assert
        ModelValidator.DensityGroups.ShouldBe(VolumeGroupNames);
        VolumeGroupNames.ShouldContain("chart");
        VolumeGroupNames.ShouldContain("edTriage");
        VolumeGroupNames.ShouldAllBe(group => ModelValidator.DensityGroupError(group) == null);
    }

    [Fact]
    public void GivenChartDensityZero_WhenRun_ThenNoChartAndIntegrityHundredPercent()
    {
        // Act
        InMemoryResourceWriter run = EngineRuns.GenerateRun(EngineRuns.Patched("""{"volumes":{"chart":{"density":0}}}"""), 42, 0, 100);

        // Assert
        run.Get(ResourceKind.IcuChartObservation).ShouldBeEmpty();
        run.Get(ResourceKind.IcuEncounter).ShouldNotBeEmpty();
        run.Get(ResourceKind.IcuOutputObservation).ShouldNotBeEmpty();
        ReferenceCensus.Dangling(run).ShouldBeEmpty();
    }
}
