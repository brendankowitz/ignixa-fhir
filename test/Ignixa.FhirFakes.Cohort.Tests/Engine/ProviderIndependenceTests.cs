// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

/// <summary>
/// Guarantee 5: changing one provider's model section changes no other provider's bytes, because
/// each provider draws only from its own keys (common random numbers).
/// </summary>
public class ProviderIndependenceTests
{
    private const ulong Seed = 42;
    private const int Patients = 40;

    private const string ChartValuePatch =
        """{"items":{"chart":{"8867-4":{"values":{"family":"quantiles","knots":[100,110,120,130,140]}}}}}""";

    private const string LabPatch =
        """{"items":{"lab":{"2951-2":{"values":{"family":"const","value":150,"knots":null}}}},"panels":{"lactate":{"weight":5}},"volumes":{"lab":{"density":2}}}""";

    private static readonly InMemoryResourceWriter Base = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, Patients);

    [Theory]
    [InlineData(ResourceKind.LabObservation)]
    [InlineData(ResourceKind.LabSpecimen)]
    [InlineData(ResourceKind.Patient)]
    [InlineData(ResourceKind.HospitalEncounter)]
    [InlineData(ResourceKind.EdEncounter)]
    [InlineData(ResourceKind.IcuEncounter)]
    [InlineData(ResourceKind.HospitalCondition)]
    [InlineData(ResourceKind.EdCondition)]
    [InlineData(ResourceKind.HospitalProcedure)]
    [InlineData(ResourceKind.EdProcedure)]
    [InlineData(ResourceKind.IcuProcedure)]
    [InlineData(ResourceKind.MedicationRequest)]
    [InlineData(ResourceKind.HospitalMedicationDispense)]
    [InlineData(ResourceKind.EdMedicationDispense)]
    [InlineData(ResourceKind.EdMedicationStatement)]
    [InlineData(ResourceKind.HospitalMedicationAdministration)]
    [InlineData(ResourceKind.IcuMedicationAdministration)]
    [InlineData(ResourceKind.MicrobiologySpecimen)]
    [InlineData(ResourceKind.MicrobiologyTestObservation)]
    [InlineData(ResourceKind.MicrobiologyOrganismObservation)]
    [InlineData(ResourceKind.MicrobiologySusceptibilityObservation)]
    [InlineData(ResourceKind.EdObservation)]
    [InlineData(ResourceKind.EdVitalSignsObservation)]
    [InlineData(ResourceKind.IcuOutputObservation)]
    [InlineData(ResourceKind.IcuProcedureDatetimeObservation)]
    public void GivenChartModelChange_WhenGenerated_ThenOtherKindBytesUnchanged(ResourceKind kind)
    {
        // Arrange: an empty kind would make the comparison vacuous.
        Base.Get(kind).ShouldNotBeEmpty();

        // Act / Assert
        KindBytes(EngineRuns.Patched(ChartValuePatch), kind).ShouldBe(Base.ToNdjson(kind));
    }

    [Fact]
    public void GivenChartModelChange_WhenGenerated_ThenChartBytesChange() =>
        KindBytes(EngineRuns.Patched(ChartValuePatch), ResourceKind.IcuChartObservation).ShouldNotBe(Base.ToNdjson(ResourceKind.IcuChartObservation));

    [Theory]
    [InlineData(ResourceKind.IcuChartObservation)]
    [InlineData(ResourceKind.Patient)]
    [InlineData(ResourceKind.HospitalEncounter)]
    [InlineData(ResourceKind.EdEncounter)]
    [InlineData(ResourceKind.IcuEncounter)]
    [InlineData(ResourceKind.HospitalCondition)]
    [InlineData(ResourceKind.EdCondition)]
    [InlineData(ResourceKind.HospitalProcedure)]
    [InlineData(ResourceKind.EdProcedure)]
    [InlineData(ResourceKind.IcuProcedure)]
    [InlineData(ResourceKind.MedicationRequest)]
    [InlineData(ResourceKind.HospitalMedicationDispense)]
    [InlineData(ResourceKind.EdMedicationDispense)]
    [InlineData(ResourceKind.EdMedicationStatement)]
    [InlineData(ResourceKind.HospitalMedicationAdministration)]
    [InlineData(ResourceKind.IcuMedicationAdministration)]
    [InlineData(ResourceKind.MicrobiologySpecimen)]
    [InlineData(ResourceKind.MicrobiologyTestObservation)]
    [InlineData(ResourceKind.MicrobiologyOrganismObservation)]
    [InlineData(ResourceKind.MicrobiologySusceptibilityObservation)]
    [InlineData(ResourceKind.EdObservation)]
    [InlineData(ResourceKind.EdVitalSignsObservation)]
    [InlineData(ResourceKind.IcuOutputObservation)]
    [InlineData(ResourceKind.IcuProcedureDatetimeObservation)]
    public void GivenLabModelChange_WhenGenerated_ThenOtherKindBytesUnchanged(ResourceKind kind)
    {
        // Arrange: an empty kind would make the comparison vacuous.
        Base.Get(kind).ShouldNotBeEmpty();

        // Act / Assert
        KindBytes(EngineRuns.Patched(LabPatch), kind).ShouldBe(Base.ToNdjson(kind));
    }

    [Fact]
    public void GivenLabModelChange_WhenGenerated_ThenLabBytesChange() =>
        KindBytes(EngineRuns.Patched(LabPatch), ResourceKind.LabObservation).ShouldNotBe(Base.ToNdjson(ResourceKind.LabObservation));

    [Fact]
    public void GivenChartDensityHalved_WhenGenerated_ThenRetainedEventsKeepTheirBytes()
    {
        // Arrange
        double halved = EngineRuns.GoldenModel.Model.Volumes.Chart!.Density / 2;
        EffectiveModel thinned = EngineRuns.Patched("""{"volumes":{"chart":{"density":""" + halved.ToString(CultureInfo.InvariantCulture) + "}}}");

        // Act
        IReadOnlyList<byte[]> thinnedChart = EngineRuns.Generate(thinned, Seed, 0, Patients).Get(ResourceKind.IcuChartObservation);

        // Assert
        thinnedChart.Count.ShouldBeGreaterThan(0);
        thinnedChart.Count.ShouldBeLessThan(Base.Get(ResourceKind.IcuChartObservation).Count);
        HashSet<string> baseLines = [.. Base.Get(ResourceKind.IcuChartObservation).Select(Convert.ToBase64String)];
        thinnedChart.ShouldAllBe(line => baseLines.Contains(Convert.ToBase64String(line)));
    }

    private static string KindBytes(EffectiveModel model, ResourceKind kind) =>
        EngineRuns.Generate(model, Seed, 0, Patients).ToNdjson(kind);
}
