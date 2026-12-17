// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Determinism;

public class WeightedChoiceTests
{
    private static readonly WeightedChoice<string> Table = new([("a", 1), ("b", 0), ("c", 3), ("d", 0)]);

    [Theory]
    [InlineData(0.0, "a")]
    [InlineData(0.2499, "a")]
    [InlineData(0.25, "c")]
    [InlineData(0.9999999, "c")]
    [InlineData(1.0, "c")]
    public void GivenDraw_WhenPicked_ThenWeightsLaidOutInTableOrder(double u, string expected) => Table.Pick(u).ShouldBe(expected);

    [Theory]
    [InlineData(0.0, 0, 0.0, 0.25)]
    [InlineData(0.1, 0, 0.0, 0.25)]
    [InlineData(0.25, 2, 0.25, 1.0)]
    [InlineData(0.5, 2, 0.25, 1.0)]
    [InlineData(1.0, 2, 0.25, 1.0)]
    public void GivenDraw_WhenPickingIndex_ThenReturnsThePickedEntryAndTheIntervalItOwns(double u, int expectedIndex, double expectedLower, double expectedUpper)
    {
        // Act
        int index = Table.PickIndex(u, out double lower, out double upper);

        // Assert
        index.ShouldBe(expectedIndex);
        lower.ShouldBe(expectedLower);
        upper.ShouldBe(expectedUpper);
        Table.Values[index].ShouldBe(Table.Pick(u));
    }

    [Fact]
    public void GivenDrawAboveShare_WhenTryPickPresent_ThenFalse() => Table.TryPickPresent(0.9, 0.5, out _).ShouldBeFalse();

    [Fact]
    public void GivenDrawBelowShare_WhenTryPickPresent_ThenRescaledDrawPicks()
    {
        // Arrange: the raw draw 0.2 would pick "a" (below 0.25); rescaled by the share it is 0.4, which picks "c".
        Table.Pick(0.2).ShouldBe("a");

        // Act
        bool present = Table.TryPickPresent(0.2, 0.5, out string? value);

        // Assert
        present.ShouldBeTrue();
        value.ShouldBe("c");
    }

    [Fact]
    public void GivenDrawOfOneAtShareOne_WhenTryPickPresent_ThenFalse() => Table.TryPickPresent(1, 1, out _).ShouldBeFalse();

    [Fact]
    public void GivenEntriesThatChangeWhenReread_WhenConstructed_ThenTableUsesTheValidatedWeights()
    {
        // Arrange: the first read of each entry gives equal weights; any later read gives "a" no weight.
        var entries = new RereadChangingEntries([("a", 1), ("b", 1)], [("a", 0), ("b", 1)]);

        // Act
        var choice = new WeightedChoice<string>(entries);

        // Assert
        choice.Pick(0.25).ShouldBe("a");
        choice.Pick(0.75).ShouldBe("b");
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-0.1)]
    [InlineData(1.5)]
    public void GivenDrawOutsideUnitInterval_WhenPicked_ThenThrows(double u) =>
        Should.Throw<ArgumentOutOfRangeException>(() => Table.Pick(u));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-0.5)]
    [InlineData(2.0)]
    public void GivenShareOutsideUnitInterval_WhenTryPickPresent_ThenThrows(double share) =>
        Should.Throw<ArgumentOutOfRangeException>(() => Table.TryPickPresent(0.1, share, out _));

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void GivenInvalidWeight_WhenConstructed_ThenThrows(double weight) =>
        Should.Throw<ArgumentException>(() => new WeightedChoice<string>([("a", 1), ("b", weight)]));

    [Fact]
    public void GivenAllZeroWeights_WhenConstructed_ThenThrows() =>
        Should.Throw<ArgumentException>(() => new WeightedChoice<string>([("a", 0)]));

    [Fact]
    public void GivenNullEntriesOrValue_WhenConstructed_ThenThrowsArgumentNullException()
    {
        Should.Throw<ArgumentNullException>(() => new WeightedChoice<string>(null!)).ParamName.ShouldBe("entries");
        Should.Throw<ArgumentNullException>(() => new WeightedChoice<string>([("a", 1), (null!, 1)])).ParamName.ShouldBe("entries");
    }

    [Fact]
    public void GivenWeightsSummingToInfinity_WhenConstructed_ThenThrows() =>
        Should.Throw<ArgumentException>(() => new WeightedChoice<string>([("a", double.MaxValue), ("b", double.MaxValue)]));

    [Fact]
    public void GivenEntriesWhoseCountGrowsWhenReread_WhenConstructed_ThenTableHasTheFirstCount()
    {
        // Arrange
        var entries = new GrowingEntries();

        // Act
        var choice = new WeightedChoice<string>(entries);

        // Assert
        choice.Values.ShouldBe(["e0", "e1"]);
        choice.Pick(0.75).ShouldBe("e1");
    }

    [Fact]
    public void GivenTinyTrailingWeight_WhenPickingIndexAtOne_ThenItsCollapsedIntervalIsPickedOnlyByOne()
    {
        // Arrange: 1e-20 is below half an ulp of 1, so the first upper bound rounds to 1 and the second entry owns [1, 1].
        var choice = new WeightedChoice<string>([("big", 1), ("tiny", 1e-20)]);

        // Act
        int atOne = choice.PickIndex(1.0, out double lower, out double upper);
        int belowOne = choice.PickIndex(Math.BitDecrement(1.0), out _, out _);

        // Assert
        atOne.ShouldBe(1);
        lower.ShouldBe(1.0);
        upper.ShouldBe(1.0);
        belowOne.ShouldBe(0);
    }

    [Theory]
    [InlineData(0.0, 1)]
    [InlineData(0.49, 1)]
    [InlineData(0.5, 3)]
    [InlineData(1.0, 3)]
    public void GivenZeroWeightsAroundPositiveOnes_WhenPicked_ThenOnlyPositiveEntriesArePicked(double u, int expected) =>
        new WeightedChoice<string>([("z0", 0), ("p1", 1), ("z2", 0), ("p3", 1), ("z4", 0)]).PickIndex(u, out _, out _).ShouldBe(expected);

    // Reports one more entry on every read of Count after the first, as a list growing under the constructor would.
    private sealed class GrowingEntries : IReadOnlyList<(string Value, double Weight)>
    {
        private int _count = 1;

        public int Count => ++_count;

        public (string Value, double Weight) this[int index] => ($"e{index}", 1);

        public IEnumerator<(string Value, double Weight)> GetEnumerator() =>
            Enumerable.Range(0, _count).Select(index => this[index]).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // Returns each entry from first on its first read and from later on every read after.
    private sealed class RereadChangingEntries((string, double)[] first, (string, double)[] later) : IReadOnlyList<(string Value, double Weight)>
    {
        private readonly bool[] _read = new bool[first.Length];

        public int Count => first.Length;

        public (string Value, double Weight) this[int index]
        {
            get
            {
                bool reread = _read[index];
                _read[index] = true;
                return reread ? later[index] : first[index];
            }
        }

        public IEnumerator<(string Value, double Weight)> GetEnumerator() => Enumerable.Range(0, Count).Select(i => this[i]).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
