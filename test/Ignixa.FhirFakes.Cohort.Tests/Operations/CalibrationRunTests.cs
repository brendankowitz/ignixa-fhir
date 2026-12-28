// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Operations;

public class CalibrationRunTests
{
    private const ulong Seed = 42;
    private const int Patients = 5;

    private static readonly Lazy<EffectiveModel> Model = new(ModelLoader.LoadDefault);

    private static readonly Lazy<CalibrationResult> FiftyPatients = new(() => CalibrationRun.Measure(Engine(), 50));

    [Fact]
    public void GivenEngine_WhenMeasured_ThenPatientTotalsByKindAndOneFacilitysReferenceTotalsSeparately()
    {
        // Arrange: NDJSON bytes are the JSON bytes plus one newline per resource.
        var expected = new NullResourceWriter();
        var facility = new NullResourceWriter();
        CohortEngine reference = Engine();
        for (long i = 0; i < Patients; i++)
        {
            reference.GeneratePatient(i, expected);
        }

        reference.GenerateReference(0, facility);

        // Act
        CalibrationResult result = CalibrationRun.Measure(Engine(), Patients);

        // Assert
        result.Patients.ShouldBe(Patients);
        result.PatientsPerFacility.ShouldBe(Model.Value.Model.Topology.PatientsPerFacility);
        result.ByKind.Keys.ShouldBe(ResourceKinds.All.Select(info => info.Name).Order(StringComparer.Ordinal));
        result.FacilityByKind.Keys.ShouldBe(ResourceKinds.All.Select(info => info.Name).Order(StringComparer.Ordinal));
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            long resources = expected.Resources(info.Kind);
            result.ByKind[info.Name].ShouldBe(new KindTotals(resources, expected.Bytes(info.Kind) + resources), info.Name);
            long facilityResources = facility.Resources(info.Kind);
            result.FacilityByKind[info.Name].ShouldBe(new KindTotals(facilityResources, facility.Bytes(info.Kind) + facilityResources), info.Name);
        }

        result.FacilityByKind[nameof(ResourceKind.Organization)].Resources.ShouldBe(1);
        result.ByKind[nameof(ResourceKind.Organization)].ShouldBe(new KindTotals(0, 0));
    }

    [Theory]
    [InlineData(ResourceKind.HospitalCondition)]
    [InlineData(ResourceKind.EdCondition)]
    [InlineData(ResourceKind.HospitalProcedure)]
    [InlineData(ResourceKind.EdProcedure)]
    [InlineData(ResourceKind.IcuProcedure)]
    public void GivenDefaultModel_WhenMeasured_ThenDiagnosisKindsAreCounted(ResourceKind kind) =>
        FiftyPatients.Value.ByKind[ResourceKinds.Get(kind).Name].Resources.ShouldBeGreaterThan(0);

    [Fact]
    public void GivenDefaultModelCalibration_WhenOneMillionPatientsEstimated_ThenReferenceKindsAreTheirFacilitiesExactly()
    {
        // Arrange: a calibration far smaller than a facility (20 of 5,000 patients), the case amortizing rounded away.
        CalibrationResult calibration = CalibrationRun.Measure(Engine(), 20);
        long facilities = 1_000_000 / Model.Value.Model.Topology.PatientsPerFacility;

        // Act
        PlanEstimate estimate = PlanCalculator.Estimate(calibration, new PlanRequest(1_000_000, null, PlanRequest.RawBasis, 16, 64_000_000_000, null, null, 20));

        // Assert
        facilities.ShouldBe(200);
        foreach (ResourceKind kind in new[] { ResourceKind.Organization, ResourceKind.Location, ResourceKind.MedicationCatalogEntry, ResourceKind.CompoundMedication })
        {
            KindTotals perFacility = calibration.FacilityByKind[kind.ToString()];
            perFacility.Resources.ShouldBeGreaterThan(0, kind.ToString());
            estimate.ByKind[kind.ToString()].ShouldBe(new KindTotals(facilities * perFacility.Resources, facilities * perFacility.Bytes), kind.ToString());
        }
    }
    [Fact]
    public void GivenFewerThanOneHundredPatients_WhenMeasured_ThenTopPercentIsTheLargestPatientsShare()
    {
        // Arrange
        CohortEngine reference = Engine();
        long[] perPatient = new long[Patients];
        for (int i = 0; i < Patients; i++)
        {
            var writer = new NullResourceWriter();
            reference.GeneratePatient(i, writer);
            perPatient[i] = writer.TotalBytes + writer.TotalResources;
        }

        // Act
        CalibrationResult result = CalibrationRun.Measure(Engine(), Patients);

        // Assert
        result.TopPercentByteShare.ShouldBe((double)perPatient.Max() / perPatient.Sum());
    }

    [Fact]
    public void GivenSameEngineInputs_WhenMeasuredTwice_ThenSameCounts()
    {
        // Act
        CalibrationResult first = CalibrationRun.Measure(Engine(), Patients);
        CalibrationResult second = CalibrationRun.Measure(Engine(), Patients);

        // Assert
        second.ByKind.ShouldBe(first.ByKind);
        second.FacilityByKind.ShouldBe(first.FacilityByKind);
        second.TopPercentByteShare.ShouldBe(first.TopPercentByteShare);
    }

    [Fact]
    public void GivenZeroPatients_WhenMeasured_ThenArgumentOutOfRange() =>
        Should.Throw<ArgumentOutOfRangeException>(() => CalibrationRun.Measure(Engine(), 0));

    [Fact]
    public void GivenACancelledToken_WhenMeasured_ThenOperationCanceled() =>
        Should.Throw<OperationCanceledException>(() => CalibrationRun.Measure(Engine(), int.MaxValue / 1024, new CancellationToken(canceled: true)));

    private static CohortEngine Engine() => CohortEngine.Create(Model.Value, new EngineOptions(Seed));

}
