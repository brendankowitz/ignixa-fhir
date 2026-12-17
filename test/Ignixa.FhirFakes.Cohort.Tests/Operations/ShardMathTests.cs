// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Operations;

public class ShardMathTests
{
    [Theory]
    [InlineData(7, 3, 0, 0, 3)]
    [InlineData(7, 3, 1, 3, 5)]
    [InlineData(7, 3, 2, 5, 7)]
    [InlineData(1, 3, 1, 1, 1)]
    [InlineData(0, 3, 0, 0, 0)]
    public void GivenPatientsAndShards_WhenRange_ThenBalanced(long p, int n, int i, long a, long b) =>
        ShardMath.Range(p, n, i).ShouldBe((a, b));

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(7, 3)]
    [InlineData(1_000_000_007, 15_625)]
    [InlineData(long.MaxValue, 7)]
    public void GivenAnySplit_WhenAllRangesTaken_ThenTheyTileThePatientsInOrder(long patients, int shards)
    {
        // Act
        var ranges = Enumerable.Range(0, shards).Select(i => ShardMath.Range(patients, shards, i)).ToArray();

        // Assert
        ranges[0].First.ShouldBe(0);
        ranges[^1].End.ShouldBe(patients);
        for (int i = 1; i < ranges.Length; i++)
        {
            ranges[i].First.ShouldBe(ranges[i - 1].End);
        }

        long[] sizes = ranges.Select(r => r.End - r.First).ToArray();
        sizes.Max().ShouldBeLessThanOrEqualTo(sizes.Min() + 1);
    }

    [Theory]
    [InlineData(-1, 1, 0)]
    [InlineData(10, 0, 0)]
    [InlineData(10, 3, -1)]
    [InlineData(10, 3, 3)]
    public void GivenInvalidArguments_WhenRange_ThenArgumentOutOfRange(long patients, int shards, int index) =>
        Should.Throw<ArgumentOutOfRangeException>(() => ShardMath.Range(patients, shards, index));

    [Fact]
    public void GivenKind_WhenPartPath_ThenPinnedLayout() =>
        RunLayout.PartPath(ResourceKind.LabObservation, 12, 3, false).ShouldBe("Observation/lab-observation/s000012-p0003.ndjson");

    [Fact]
    public void GivenCompressed_WhenPartPath_ThenGzSuffix() =>
        RunLayout.PartPath(ResourceKind.Patient, 0, 0, true).ShouldBe("Patient/patient/s000000-p0000.ndjson.gz");

    [Fact]
    public void GivenShard_WhenManifestPath_ThenPinnedLayout() =>
        RunLayout.ManifestPath(12).ShouldBe("_manifests/shard-000012.json");

    [Fact]
    public void GivenShard_WhenLedgerPath_ThenPinnedLayoutThatNoCorpusReaderTakesForNdjson() =>
        RunLayout.LedgerPath(12).ShouldSatisfyAllConditions(
            path => path.ShouldBe("_ledger/shard-000012.ledger.jsonl"),
            path => path.ShouldNotEndWith(".ndjson"),
            _ => Should.Throw<ArgumentOutOfRangeException>(() => RunLayout.LedgerPath(-1)));

    [Fact]
    public void GivenShardAndKind_WhenPartPrefix_ThenPrefixesThatShardsPartsOnly() =>
        RunLayout.PartPrefix(ResourceKind.LabObservation, 12).ShouldSatisfyAllConditions(
            prefix => prefix.ShouldBe("Observation/lab-observation/s000012-"),
            prefix => RunLayout.PartPath(ResourceKind.LabObservation, 12, 7, true).ShouldStartWith(prefix),
            prefix => RunLayout.PartPath(ResourceKind.LabObservation, 120, 0, false).ShouldNotStartWith(prefix));

    [Fact]
    public void GivenKind_WhenKindPrefix_ThenPrefixesEveryShardsPartsOfThatKindOnly() =>
        RunLayout.KindPrefix(ResourceKind.LabObservation).ShouldSatisfyAllConditions(
            prefix => prefix.ShouldBe("Observation/lab-observation/"),
            prefix => RunLayout.PartPrefix(ResourceKind.LabObservation, 120).ShouldStartWith(prefix),
            prefix => RunLayout.PartPath(ResourceKind.IcuChartObservation, 0, 0, false).ShouldNotStartWith(prefix));

    [Fact]
    public void GivenShard_WhenManifestPrefix_ThenPrefixesManifests() =>
        RunLayout.ManifestPath(12).ShouldStartWith(RunLayout.ManifestPrefix);

    [Fact]
    public void GivenNegativeShardOrPart_WhenLayoutPath_ThenArgumentOutOfRange() =>
        ResourceKind.Patient.ShouldSatisfyAllConditions(
            kind => Should.Throw<ArgumentOutOfRangeException>(() => RunLayout.PartPath(kind, -1, 0, false)),
            kind => Should.Throw<ArgumentOutOfRangeException>(() => RunLayout.PartPath(kind, 0, -1, false)),
            kind => Should.Throw<ArgumentOutOfRangeException>(() => RunLayout.PartPrefix(kind, -1)),
            _ => Should.Throw<ArgumentOutOfRangeException>(() => RunLayout.ManifestPath(-1)));
}
