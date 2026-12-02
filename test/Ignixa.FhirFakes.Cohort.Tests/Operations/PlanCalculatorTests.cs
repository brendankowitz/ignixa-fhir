// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Operations;

public class PlanCalculatorTests
{
    private const long OnePetabyte = 1_000_000_000_000_000;

    [Fact]
    public void GivenTenMbPerPatientAndOnePb_WhenEstimated_ThenHundredMillionPatients() =>
        Est(perPatient: 10_000_000, target: OnePetabyte).Patients.ShouldBe(100_000_000);

    [Fact]
    public void GivenSixtyFourGbShards_WhenEstimated_ThenFifteenThousandSixHundredTwentyFiveShards() =>
        Est(perPatient: 10_000_000, target: OnePetabyte, shard: 64_000_000_000).Shards.ShouldBe(15_625);

    [Fact]
    public void GivenTwentyMbPerSecond_WhenEstimated_ThenCoreHours() =>
        Est(target: OnePetabyte, mbps: 20).CoreHours.ShouldBe(13_888.889, 0.001);

    [Fact]
    public void GivenDayDeadline_WhenEstimated_ThenCores() =>
        Est(target: OnePetabyte, mbps: 20, deadline: TimeSpan.FromHours(24)).CoresForDeadline.ShouldBe(579);

    [Fact]
    public void GivenCompressedBasisRatioSixteen_WhenEstimated_ThenSixteenTimesPatients() =>
        Est(perPatient: 10_000_000, target: OnePetabyte, basis: "compressed", ratio: 16).Patients.ShouldBe(1_600_000_000);

    [Fact]
    public void GivenTargetNotAMultipleOfPerPatient_WhenEstimated_ThenPatientsRoundDown() =>
        Est(perPatient: 3, target: 10).Patients.ShouldBe(3);

    [Fact]
    public void GivenCalibrationOfSeveralPatientsAndKinds_WhenEstimatedForPatients_ThenKindsScaleByAverage()
    {
        // Arrange
        var calibration = new CalibrationResult(
            patients: 4,
            byKind: Kinds(("Patient", new KindTotals(4, 400)), ("LabObservation", new KindTotals(40, 4_000))),
            topPercentByteShare: 0.25,
            elapsed: TimeSpan.Zero);

        // Act
        PlanEstimate estimate = PlanCalculator.Estimate(calibration, Request(patients: 10));

        // Assert
        estimate.ShouldSatisfyAllConditions(
            e => e.Patients.ShouldBe(10),
            e => e.ByKind["Patient"].ShouldBe(new KindTotals(10, 1_000)),
            e => e.ByKind["LabObservation"].ShouldBe(new KindTotals(100, 10_000)),
            e => e.ByKind.Keys.ShouldBe(["LabObservation", "Patient"]),
            e => e.Resources.ShouldBe(110),
            e => e.Bytes.ShouldBe(11_000));
    }

    [Fact]
    public void GivenShardSmallerThanAPatient_WhenEstimated_ThenOneShardPerPatientAtMost() =>
        Est(perPatient: 10_000_000, patients: 3, shard: 1_000_000).Shards.ShouldBe(3);

    [Fact]
    public void GivenZeroPatients_WhenEstimated_ThenOneEmptyShard() =>
        Est(patients: 0).ShouldSatisfyAllConditions(
            e => e.Shards.ShouldBe(1),
            e => e.Bytes.ShouldBe(0),
            e => e.ObjectCount.ShouldBe(1));

    [Fact]
    public void GivenCores_WhenEstimated_ThenWallClockIsCoreHoursOverCores() =>
        Est(target: OnePetabyte, mbps: 20, cores: 1_000).WallClock!.Value.TotalHours.ShouldBe(13.888889, 0.000001);

    [Fact]
    public void GivenNeitherCoresNorDeadline_WhenEstimated_ThenNoWallClockOrCores() =>
        Est(target: OnePetabyte).ShouldSatisfyAllConditions(e => e.WallClock.ShouldBeNull(), e => e.CoresForDeadline.ShouldBeNull());

    [Fact]
    public void GivenOneShardOfFourParts_WhenEstimated_ThenObjectsArePartsPlusManifest() =>
        Est(perPatient: 10_000_000, patients: 100, shard: 64_000_000_000, part: 256_000_000).ObjectCount.ShouldBe(5);

    [Fact]
    public void GivenRareKind_WhenEstimated_ThenOnlyShardsThatCanHoldItCountParts()
    {
        // Arrange: 2 rare resources across 10 shards, so at most 2 shards hold a part of that kind.
        var calibration = new CalibrationResult(
            patients: 10,
            byKind: Kinds(("Patient", new KindTotals(10, 1_000)), ("MicrobiologySpecimen", new KindTotals(2, 200))),
            topPercentByteShare: 0.1,
            elapsed: TimeSpan.Zero);

        // Act
        PlanEstimate estimate = PlanCalculator.Estimate(calibration, Request(patients: 10, shard: 100));

        // Assert: 10 manifests, 10 Patient parts, 2 MicrobiologySpecimen parts.
        estimate.ShouldSatisfyAllConditions(e => e.Shards.ShouldBe(10), e => e.ObjectCount.ShouldBe(22));
    }

    [Theory]
    [InlineData(0.16, true)]
    [InlineData(0.15, false)]
    [InlineData(0.01, false)]
    public void GivenTopPercentByteShare_WhenEstimated_ThenHeavyTailWarningAboveThreshold(double share, bool warning) =>
        Est(target: OnePetabyte, share: share).HeavyTailWarning.ShouldBe(warning);

    [Fact]
    public void GivenCalibrationWithNoBytes_WhenEstimatedForTarget_ThenInvalidOperation() =>
        Should.Throw<InvalidOperationException>(() => Est(perPatient: 0, target: OnePetabyte));

    [Fact]
    public void GivenTargetBeyondInt64Patients_WhenEstimated_ThenOverflow() =>
        Should.Throw<OverflowException>(() => Est(perPatient: 1, target: long.MaxValue, basis: "compressed", ratio: 16));

    [Theory]
    [InlineData(10L, 10L, "raw", 16d, 1L, null, null, 20d)]
    [InlineData(null, null, "raw", 16d, 1L, null, null, 20d)]
    [InlineData(-1L, null, "raw", 16d, 1L, null, null, 20d)]
    [InlineData(null, -1L, "raw", 16d, 1L, null, null, 20d)]
    [InlineData(10L, null, "gzip", 16d, 1L, null, null, 20d)]
    [InlineData(10L, null, "raw", 0d, 1L, null, null, 20d)]
    [InlineData(10L, null, "raw", 16d, 0L, null, null, 20d)]
    [InlineData(10L, null, "raw", 16d, 1L, 0, null, 20d)]
    [InlineData(10L, null, "raw", 16d, 1L, 4, 24d, 20d)]
    [InlineData(10L, null, "raw", 16d, 1L, null, 0d, 20d)]
    [InlineData(10L, null, "raw", 16d, 1L, null, null, 0d)]
    [InlineData(10L, null, "raw", double.NaN, 1L, null, null, 20d)]
    public void GivenInvalidRequest_WhenConstructed_ThenArgumentException(
        long? patients, long? target, string basis, double ratio, long shard, int? cores, double? deadlineHours, double mbps) =>
        Should.Throw<ArgumentException>(() => new PlanRequest(
            patients, target, basis, ratio, shard, cores, deadlineHours is { } hours ? TimeSpan.FromHours(hours) : null, mbps));

    [Fact]
    public void GivenInvalidPartBytes_WhenConstructed_ThenArgumentException() =>
        Should.Throw<ArgumentException>(() => new PlanRequest(10, null, PlanRequest.RawBasis, 16, 1, null, null, 20, partBytes: 0));

    [Fact]
    public void GivenDefaultishCalibration_WhenEstimatedForOneMillionPatients_ThenReferenceKindsAreExactPerFacility()
    {
        // Arrange: 2,000 calibration patients over facilities of 5,000 (a share of 0.4, which used to round
        // Organization to 0); one facility holds 1 organization, 6 locations and 2 compounds.
        var calibration = new CalibrationResult(
            patients: 2_000,
            byKind: Kinds(("Patient", new KindTotals(2_000, 2_000_000))),
            topPercentByteShare: 0.01,
            elapsed: TimeSpan.Zero,
            facilityByKind: Kinds(
                ("Organization", new KindTotals(1, 400)),
                ("Location", new KindTotals(6, 3_000)),
                ("CompoundMedication", new KindTotals(2, 1_100))),
            patientsPerFacility: 5_000);

        // Act
        PlanEstimate estimate = PlanCalculator.Estimate(calibration, Request(patients: 1_000_000));

        // Assert: 1,000,000 patients are exactly 200 facilities.
        estimate.ShouldSatisfyAllConditions(
            e => e.ByKind["Organization"].ShouldBe(new KindTotals(200, 80_000)),
            e => e.ByKind["Location"].ShouldBe(new KindTotals(1_200, 600_000)),
            e => e.ByKind["CompoundMedication"].ShouldBe(new KindTotals(400, 220_000)),
            e => e.ByKind["Patient"].ShouldBe(new KindTotals(1_000_000, 1_000_000_000)),
            e => e.Resources.ShouldBe(1_000_000 + 200 + 1_200 + 400),
            e => e.Bytes.ShouldBe(1_000_000_000 + 80_000 + 600_000 + 220_000));
    }

    [Theory]
    [InlineData(0L, 0L)]
    [InlineData(1L, 1L)]
    [InlineData(5_000L, 1L)]
    [InlineData(5_001L, 2L)]
    [InlineData(1_000_000L, 200L)]
    public void GivenPatientCount_WhenFacilitiesEstimated_ThenEveryStartedFacilityCounts(long patients, long organizations) =>
        PlanCalculator.Estimate(
                new CalibrationResult(1, Kinds(("Patient", new KindTotals(1, 10))), 0.01, TimeSpan.Zero, Kinds(("Organization", new KindTotals(1, 400))), 5_000),
                Request(patients: patients))
            .ByKind["Organization"].Resources.ShouldBe(organizations);

    [Fact]
    public void GivenReferenceKinds_WhenObjectsCounted_ThenOnlyFacilityOwningShardsHoldTheirParts()
    {
        // Arrange: 10 patients over facilities of 4 (3 facilities) split into 10 one-patient shards. Locations have
        // 6 resources per facility, but only the 3 shards that own a facility hold a Location part.
        var calibration = new CalibrationResult(
            patients: 1,
            byKind: Kinds(("Patient", new KindTotals(1, 1_000))),
            topPercentByteShare: 0.01,
            elapsed: TimeSpan.Zero,
            facilityByKind: Kinds(("Organization", new KindTotals(1, 400)), ("Location", new KindTotals(6, 2_400))),
            patientsPerFacility: 4);

        // Act
        PlanEstimate estimate = PlanCalculator.Estimate(calibration, Request(patients: 10, shard: 1_000));

        // Assert: 10 manifests, 10 Patient parts, 3 Organization parts, 3 Location parts.
        estimate.ShouldSatisfyAllConditions(
            e => e.Shards.ShouldBe(10),
            e => e.ByKind["Organization"].ShouldBe(new KindTotals(3, 1_200)),
            e => e.ObjectCount.ShouldBe(26));
    }

    [Fact]
    public void GivenReferenceBytes_WhenEstimatedForTarget_ThenTheyAreAmortizedPerPatient()
    {
        // Arrange: 900 bytes per patient plus a 1,000-byte facility per 10 patients is 1,000 bytes per patient.
        var calibration = new CalibrationResult(
            patients: 2,
            byKind: Kinds(("Patient", new KindTotals(2, 1_800))),
            topPercentByteShare: 0.01,
            elapsed: TimeSpan.Zero,
            facilityByKind: Kinds(("Organization", new KindTotals(1, 1_000))),
            patientsPerFacility: 10);

        // Act / Assert
        PlanCalculator.Estimate(calibration, Request(target: 1_000_000)).Patients.ShouldBe(1_000);
    }

    [Fact]
    public void GivenOnlyReferenceBytes_WhenEstimatedForTarget_ThenSized() =>
        PlanCalculator.Estimate(
                new CalibrationResult(1, Kinds(("Patient", new KindTotals(1, 0))), 0.01, TimeSpan.Zero, Kinds(("Organization", new KindTotals(1, 100))), 2),
                Request(target: 1_000))
            .Patients.ShouldBe(20);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void GivenNonPositivePatientsPerFacility_WhenCalibrationConstructed_ThenArgumentException(int patientsPerFacility) =>
        Should.Throw<ArgumentException>(() => new CalibrationResult(1, Kinds(("Patient", new KindTotals(1, 1))), 0.01, TimeSpan.Zero, Kinds(), patientsPerFacility));

    [Theory]
    [InlineData(0, 0.1)]
    [InlineData(1, -0.1)]
    [InlineData(1, 1.1)]
    public void GivenInvalidCalibration_WhenConstructed_ThenArgumentException(int patients, double share) =>
        Should.Throw<ArgumentException>(() => new CalibrationResult(patients, Kinds(("Patient", new KindTotals(1, 1))), share, TimeSpan.Zero));

    private static PlanEstimate Est(
        long perPatient = 10_000_000,
        long? patients = null,
        long? target = null,
        long shard = 64_000_000_000,
        double mbps = 20,
        TimeSpan? deadline = null,
        int? cores = null,
        string basis = "raw",
        double ratio = 16,
        long part = 256_000_000,
        double share = 0.01) =>
        PlanCalculator.Estimate(
            new CalibrationResult(1, Kinds(("Patient", new KindTotals(1, perPatient))), share, TimeSpan.Zero),
            Request(patients, target, shard, mbps, deadline, cores, basis, ratio, part));

    private static PlanRequest Request(
        long? patients = null,
        long? target = null,
        long shard = 64_000_000_000,
        double mbps = 20,
        TimeSpan? deadline = null,
        int? cores = null,
        string basis = "raw",
        double ratio = 16,
        long part = 256_000_000) =>
        new(patients, target, basis, ratio, shard, cores, deadline, mbps, part);

    private static SortedDictionary<string, KindTotals> Kinds(params (string Name, KindTotals Totals)[] kinds)
    {
        var sorted = new SortedDictionary<string, KindTotals>(StringComparer.Ordinal);
        foreach ((string name, KindTotals totals) in kinds)
        {
            sorted.Add(name, totals);
        }

        return sorted;
    }
}
