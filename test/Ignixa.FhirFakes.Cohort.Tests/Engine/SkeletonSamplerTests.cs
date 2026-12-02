// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

public class SkeletonSamplerTests
{
    private const ulong Seed = 42;

    private static readonly EffectiveModel DefaultModel = ModelLoader.LoadDefault();

    private static readonly PatientSkeleton[] DefaultPatients = Sample(S(), 1000);

    [Fact]
    public void GivenSameSeedAndIndex_WhenSampledTwice_ThenEqual() => S().Sample(42, 7).ShouldBeEquivalentTo(S().Sample(42, 7));

    [Fact]
    public void GivenStays_WhenSampled_ThenOrderedAndNonOverlapping() => DefaultPatients.ShouldAllBe(p => Ordered(p.Stays));

    [Fact]
    public void GivenIcuStay_WhenSampled_ThenWithinAdmission() => IcuStays().ShouldAllBe(s => s.IcuStartEpoch >= s.AdmitEpoch && s.IcuStartEpoch <= s.IcuEndEpoch && s.IcuEndEpoch <= s.DischargeEpoch);

    [Fact]
    public void GivenBirths_WhenSampled_ThenFarFutureAnchors() => DefaultPatients.Select(p => p.BirthEpoch).ShouldAllBe(b => Year(b) >= 2062 && Year(b) <= 2106);

    [Fact]
    public void GivenLos_WhenBinned_ThenMatchesTopologyBins() => AllStays().ShouldAllBe(s => s.LosBin == ExpectedBin(s));

    [Fact]
    public void GivenSeparatelyConstructedSamplers_WhenManyPatientsSampled_ThenIdentical()
    {
        // Arrange
        SkeletonSampler first = S();
        SkeletonSampler second = S();

        // Act / Assert
        for (long i = 0; i < 200; i++)
        {
            first.Sample(Seed, i).ShouldBeEquivalentTo(second.Sample(Seed, i));
        }
    }

    [Fact]
    public void GivenDifferentSeeds_WhenSampled_ThenSkeletonsDiffer()
    {
        // Arrange
        SkeletonSampler sampler = S();

        // Act
        PatientSkeleton[] a = [.. Enumerable.Range(0, 50).Select(i => sampler.Sample(1, i))];
        PatientSkeleton[] b = [.. Enumerable.Range(0, 50).Select(i => sampler.Sample(2, i))];

        // Assert
        a.Zip(b).Count(pair => pair.First.BirthEpoch == pair.Second.BirthEpoch).ShouldBeLessThan(5);
        a.Zip(b).Count(pair => pair.First.Stays[0].AdmitEpoch == pair.Second.Stays[0].AdmitEpoch).ShouldBeLessThan(5);
    }

    [Fact]
    public void GivenDifferentPatientIndexes_WhenSampled_ThenSkeletonsDiffer() =>
        DefaultPatients.Select(p => p.BirthEpoch).Distinct().Count().ShouldBeGreaterThan(990);

    [Fact]
    public void GivenPatient_WhenSampled_ThenIndexAndOrdinalsRecorded()
    {
        // Act
        PatientSkeleton patient = DefaultPatients[123];

        // Assert
        patient.PatientIndex.ShouldBe(123);
        patient.Stays.Select(s => s.Ordinal).ShouldBe(Enumerable.Range(0, patient.Stays.Count));
    }

    [Fact]
    public void GivenDefaultModel_WhenTwoThousandSampled_ThenStayCountMedianMatchesModel()
    {
        // Arrange
        SkeletonSampler sampler = S();
        double modelMedian = DistributionFactory.Create(DefaultModel.Model.Topology.StaysPerPatient, "$.topology.staysPerPatient").Sample(0.5);

        // Act
        int[] counts = [.. Enumerable.Range(0, 2000).Select(i => sampler.Sample(Seed, i).Stays.Count).Order()];

        // Assert
        counts.ShouldAllBe(c => c >= 1);
        double median = counts[counts.Length / 2];
        Math.Abs(median - modelMedian).ShouldBeLessThanOrEqualTo(1.0);
        counts.ShouldContain(c => c > 1);
    }

    [Fact]
    public void GivenDefaultModel_WhenSampled_ThenGendersFromModel() =>
        DefaultPatients.Select(p => p.Gender).Distinct().Order(StringComparer.Ordinal).ShouldBe(["female", "male"]);

    [Fact]
    public void GivenDefaultModel_WhenSampled_ThenEdAndIcuSharesRoughlyMatch()
    {
        // Act
        StaySkeleton[] stays = [.. AllStays()];

        // Assert
        double edShare = stays.Count(s => s.EdArrivalEpoch is not null) / (double)stays.Length;
        double icuShare = stays.Count(s => s.IcuStartEpoch is not null) / (double)stays.Length;
        edShare.ShouldBe(DefaultModel.Model.Topology.EdShare, 0.05);
        icuShare.ShouldBe(DefaultModel.Model.Topology.IcuShare, 0.05);
    }

    [Fact]
    public void GivenEdStays_WhenSampled_ThenEdArrivalPrecedesAdmissionAndDepartsAtAdmission() =>
        AllStays().Where(s => s.EdArrivalEpoch is not null).ShouldAllBe(s => s.EdArrivalEpoch <= s.AdmitEpoch && s.EdDepartEpoch == s.AdmitEpoch);

    [Fact]
    public void GivenNonEdStays_WhenSampled_ThenNoEdTimes() =>
        AllStays().Where(s => s.EdArrivalEpoch is null).ShouldAllBe(s => s.EdDepartEpoch == null);

    [Fact]
    public void GivenNonIcuStays_WhenSampled_ThenNoIcuTimes() =>
        AllStays().Where(s => s.IcuStartEpoch is null).ShouldAllBe(s => s.IcuEndEpoch == null);

    [Fact]
    public void GivenConstantEdToAdmissionHours_WhenSampled_ThenEdArrivalIsThatManyHoursBeforeAdmission()
    {
        // Arrange
        SkeletonSampler sampler = Over("""{"timeline":{"edToAdmissionHours":{"family":"const","value":4,"knots":null}},"topology":{"edShare":1}}""");

        // Act
        StaySkeleton[] stays = [.. Sample(sampler, 100).SelectMany(p => p.Stays)];

        // Assert
        stays.ShouldAllBe(s => s.AdmitEpoch - s.EdArrivalEpoch == 4 * 3600 && s.EdDepartEpoch == s.AdmitEpoch);
    }

    [Fact]
    public void GivenZeroShares_WhenSampled_ThenNoEdOrIcu()
    {
        // Arrange
        SkeletonSampler sampler = Over("""{"topology":{"edShare":0,"icuShare":0}}""");

        // Act
        StaySkeleton[] stays = [.. Sample(sampler, 200).SelectMany(p => p.Stays)];

        // Assert
        stays.ShouldAllBe(s => s.EdArrivalEpoch == null && s.EdDepartEpoch == null && s.IcuStartEpoch == null && s.IcuEndEpoch == null);
    }

    [Fact]
    public void GivenIcuLongerThanStay_WhenSampled_ThenIcuClampedToWholeStay()
    {
        // Arrange
        SkeletonSampler sampler = Over("""{"topology":{"icuShare":1,"losDays":{"family":"const","value":1,"knots":null},"icuLosDays":{"family":"const","value":100,"knots":null}}}""");

        // Act
        StaySkeleton[] stays = [.. Sample(sampler, 100).SelectMany(p => p.Stays)];

        // Assert
        stays.ShouldAllBe(s => s.IcuStartEpoch == s.AdmitEpoch && s.IcuEndEpoch == s.DischargeEpoch && s.DischargeEpoch - s.AdmitEpoch == 86400);
    }

    [Fact]
    public void GivenIcuShorterThanStay_WhenSampled_ThenIcuHasItsLengthAndStartsAtVaryingOffsets()
    {
        // Arrange
        SkeletonSampler sampler = Over("""{"topology":{"icuShare":1,"losDays":{"family":"const","value":10,"knots":null},"icuLosDays":{"family":"const","value":2,"knots":null}}}""");

        // Act
        StaySkeleton[] stays = [.. Sample(sampler, 100).SelectMany(p => p.Stays)];

        // Assert
        stays.ShouldAllBe(s => s.IcuEndEpoch - s.IcuStartEpoch == 2 * 86400 && s.IcuStartEpoch >= s.AdmitEpoch && s.IcuEndEpoch <= s.DischargeEpoch);
        stays.Select(s => s.IcuStartEpoch - s.AdmitEpoch).Distinct().Count().ShouldBeGreaterThan(50);
    }

    [Fact]
    public void GivenConstantBirthAndAge_WhenSampled_ThenFirstAdmissionAtThatAge()
    {
        // Arrange
        SkeletonSampler sampler = Over("""{"population":{"birthYear":{"family":"const","value":2070,"knots":null},"ageAtFirstAdmission":{"family":"const","value":30,"knots":null}},"topology":{"edShare":0}}""");

        // Act
        PatientSkeleton patient = sampler.Sample(Seed, 0);

        // Assert
        patient.BirthEpoch.ShouldBe(CivilCalendar.DaysFromCivil(2070, 1, 1) * 86400);
        patient.Stays[0].AdmitEpoch.ShouldBe(CivilCalendar.DaysFromCivil(2100, 1, 1) * 86400);
    }

    [Fact]
    public void GivenFractionalBirthYear_WhenSampled_ThenFractionOfThatYear()
    {
        // Arrange: 2072 is a leap year of 366 days, so half of it is 183 days.
        SkeletonSampler sampler = Over("""{"population":{"birthYear":{"family":"const","value":2072.5,"knots":null}}}""");

        // Act
        long birth = sampler.Sample(Seed, 0).BirthEpoch;

        // Assert
        birth.ShouldBe((CivilCalendar.DaysFromCivil(2072, 1, 1) + 183) * 86400);
    }

    [Fact]
    public void GivenConstantGapAndStayCount_WhenSampled_ThenNextAdmissionFollowsDischargeByGap()
    {
        // Arrange
        SkeletonSampler sampler = Over("""{"timeline":{"interAdmissionGapDays":{"family":"const","value":10,"knots":null}},"topology":{"edShare":0,"staysPerPatient":{"family":"const","value":3,"knots":null}}}""");

        // Act
        PatientSkeleton[] patients = Sample(sampler, 50);

        // Assert
        patients.ShouldAllBe(p => p.Stays.Count == 3);
        patients.ShouldAllBe(p => p.Stays[1].AdmitEpoch - p.Stays[0].DischargeEpoch == 10 * 86400 && p.Stays[2].AdmitEpoch - p.Stays[1].DischargeEpoch == 10 * 86400);
    }

    [Fact]
    public void GivenEdStayAfterAnother_WhenSampled_ThenEdArrivalFollowsPreviousDischargeByGap()
    {
        // Arrange
        SkeletonSampler sampler = Over("""{"timeline":{"interAdmissionGapDays":{"family":"const","value":0,"knots":null},"edToAdmissionHours":{"family":"const","value":6,"knots":null}},"topology":{"edShare":1,"staysPerPatient":{"family":"const","value":2,"knots":null}}}""");

        // Act
        PatientSkeleton[] patients = Sample(sampler, 50);

        // Assert
        patients.ShouldAllBe(p => p.Stays[1].EdArrivalEpoch == p.Stays[0].DischargeEpoch && p.Stays[1].AdmitEpoch == p.Stays[0].DischargeEpoch + (6 * 3600));
    }

    [Fact]
    public void GivenFractionalStayCount_WhenSampled_ThenRoundedHalfAwayFromZero()
    {
        // Arrange
        SkeletonSampler sampler = Over("""{"topology":{"staysPerPatient":{"family":"const","value":2.5,"knots":null}}}""");

        // Act / Assert
        sampler.Sample(Seed, 0).Stays.Count.ShouldBe(3);
    }

    [Fact]
    public void GivenNullModel_WhenConstructed_ThenThrows() => Should.Throw<ArgumentNullException>(() => new SkeletonSampler(null!));

    private static SkeletonSampler S() => new(DefaultModel);

    private static SkeletonSampler Over(string patch) =>
        new(ModelLoader.Load([new ModelLayer("default", DefaultModel.Merged), ModelLoader.ReadLayer("patch", Encoding.UTF8.GetBytes(patch))]));

    private static PatientSkeleton[] Sample(SkeletonSampler sampler, int count) => [.. Enumerable.Range(0, count).Select(i => sampler.Sample(Seed, i))];

    private static IEnumerable<StaySkeleton> AllStays() => DefaultPatients.SelectMany(p => p.Stays);

    private static IEnumerable<StaySkeleton> IcuStays() => AllStays().Where(s => s.IcuStartEpoch is not null);

    private static bool Ordered(IReadOnlyList<StaySkeleton> stays)
    {
        for (int i = 0; i < stays.Count; i++)
        {
            StaySkeleton stay = stays[i];
            if (stay.AdmitEpoch > stay.DischargeEpoch)
            {
                return false;
            }

            if (i > 0 && (stay.EdArrivalEpoch ?? stay.AdmitEpoch) < stays[i - 1].DischargeEpoch)
            {
                return false;
            }
        }

        return stays.Count > 0;
    }

    private static long Year(long epochSeconds) => CivilCalendar.CivilFromDays(CivilCalendar.SplitEpochSeconds(epochSeconds).Day).Year;

    private static string ExpectedBin(StaySkeleton stay)
    {
        double losDays = (stay.DischargeEpoch - stay.AdmitEpoch) / 86400.0;
        KeyValuePair<string, LosBin>[] bins = [.. DefaultModel.Model.Topology.LosBins.OrderBy(b => b.Value.UpperDays ?? double.PositiveInfinity)];
        return bins.First(b => b.Value.UpperDays is not { } upper || losDays < upper).Key;
    }
}
