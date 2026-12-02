// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// The bounded, insertion-order independent quantile sketch: accuracy against exact order statistics, identical state
/// for one multiset in any order, the bucket bound, and patient-sized knot windows.
/// </summary>
public class QuantileSketchTests
{
    private const int Million = 1_000_000;

    [Fact]
    public void GivenMillionUniformValues_WhenKnotsTaken_ThenEveryKnotIsWithinFiveThousandthsOfTheExactQuantile()
    {
        // Arrange
        double[] values = [.. Enumerable.Range(0, Million).Select(i => Uniform((ulong)i))];
        var sketch = new QuantileSketch(QuantileSketch.DefaultCapacity);
        foreach (double value in values)
        {
            sketch.Add(value);
        }

        Array.Sort(values);

        // Act
        IReadOnlyList<double> knots = sketch.Knots(33);

        // Assert
        sketch.Count.ShouldBe(Million);
        sketch.BucketCount.ShouldBeLessThanOrEqualTo(QuantileSketch.DefaultCapacity);
        sketch.BucketCount.ShouldBeGreaterThan(100, "a million distinct values must have forced the sketch to merge buckets");
        for (int i = 0; i < knots.Count; i++)
        {
            knots[i].ShouldBe(ExactQuantile(values, (double)i / (knots.Count - 1)), 0.005, $"knot {i}");
        }

        knots[0].ShouldBe(values[0]);
        knots[^1].ShouldBe(values[^1]);
    }

    [Fact]
    public void GivenSameMultisetInThreeOrders_WhenSketched_ThenEveryResultIsBitIdentical()
    {
        // Arrange: repeated values, several per patient, more distinct values than the capacity so buckets merge.
        (double Value, ulong Patient)[] ascending =
        [
            .. Enumerable.Range(0, 200_000)
                .Select(i => (Value: Math.Round(Uniform((ulong)i) * 1000, 1), Patient: (ulong)(i % 997) + 1))
                .OrderBy(pair => pair.Value)
                .ThenBy(pair => pair.Patient),
        ];
        (double Value, ulong Patient)[] descending = [.. Enumerable.Reverse(ascending)];
        (double Value, ulong Patient)[] shuffled = [.. ascending.Select((pair, i) => (pair, Order: StableHash.Mix((ulong)i + 7))).OrderBy(x => x.Order).Select(x => x.pair)];

        // Act
        string first = Sketch(ascending, out int buckets);
        string second = Sketch(descending, out _);
        string third = Sketch(shuffled, out _);

        // Assert
        buckets.ShouldBeInRange(100, 512, "the 10,000 distinct values were merged down to the capacity");
        second.ShouldBe(first);
        third.ShouldBe(first);

        // Every observable result, as exact bits.
        static string Sketch((double Value, ulong Patient)[] values, out int buckets)
        {
            var sketch = new QuantileSketch(capacity: 512, patientsPerWindow: 10);
            foreach ((double value, ulong patient) in values)
            {
                sketch.Add(value, patient);
            }

            buckets = sketch.BucketCount;
            return string.Join(
                " | ",
                sketch.Count,
                sketch.BucketCount,
                string.Join(",", sketch.Knots(33).Select(BitConverter.DoubleToInt64Bits)),
                string.Join(",", sketch.WindowedKnots(17).Select(BitConverter.DoubleToInt64Bits)),
                sketch.DistinctPatients);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(64)]
    [InlineData(256)]
    public void GivenCapacity_WhenAMillionDistinctValuesAreAdded_ThenBucketsNeverExceedItAndExtremesStayExact(int capacity)
    {
        // Arrange
        var sketch = new QuantileSketch(capacity, patientsPerWindow: 3);
        double min = double.MaxValue;
        double max = double.MinValue;

        // Act / Assert
        for (int i = 0; i < Million; i++)
        {
            // Signed values spanning many binades, so the merge crosses zero and exponents.
            double value = (Uniform((ulong)i) - 0.25) * 1e6;
            min = Math.Min(min, value);
            max = Math.Max(max, value);
            sketch.Add(value, (ulong)(i % 50));
            if (i % 50_000 == 0)
            {
                sketch.BucketCount.ShouldBeLessThanOrEqualTo(capacity);
            }
        }

        IReadOnlyList<double> knots = sketch.Knots(9);
        sketch.BucketCount.ShouldBeLessThanOrEqualTo(capacity);
        knots[0].ShouldBe(min);
        knots[^1].ShouldBe(max);
        knots.ShouldBeInOrder(SortDirection.Ascending);
        double[] windowed = sketch.WindowedKnots(9);
        windowed.ShouldBeInOrder(SortDirection.Ascending);
        windowed.ShouldAllBe(knot => knot >= min && knot <= max);
    }

    [Fact]
    public void GivenFewerDistinctValuesThanCapacity_WhenKnotsTaken_ThenTheyAreTheExactInterpolatedQuantiles()
    {
        // Arrange: integers 0..99, each repeated a different number of times.
        double[] values = [.. Enumerable.Range(0, 100).SelectMany(v => Enumerable.Repeat((double)v, 1 + (v % 7)))];
        var sketch = new QuantileSketch(QuantileSketch.DefaultCapacity);
        foreach (double value in Enumerable.Reverse(values))
        {
            sketch.Add(value);
        }

        // Act
        IReadOnlyList<double> knots = sketch.Knots(33);

        // Assert
        sketch.BucketCount.ShouldBe(100);
        for (int i = 0; i < knots.Count; i++)
        {
            knots[i].ShouldBe(ExactQuantile(values, (double)i / (knots.Count - 1)), 1e-12, $"knot {i}");
        }
    }

    [Fact]
    public void GivenOnePatientWithManyExtremeValues_WhenWindowedKnotsTaken_ThenTheTopWindowSpansTheThresholdOfPatients()
    {
        // Arrange: patient 0 has 1000 values of 200; patients 1..30 have one value each, 100..129.
        var sketch = new QuantileSketch(QuantileSketch.DefaultCapacity, patientsPerWindow: 10);
        for (int i = 0; i < 1000; i++)
        {
            sketch.Add(200, 0);
        }

        for (int p = 1; p <= 30; p++)
        {
            sketch.Add(99 + p, (ulong)p);
        }

        // Act
        double[] knots = sketch.WindowedKnots(4);

        // Assert: a value-sized window of 10 would be patient 0's value alone; the patient-sized window must add the
        // nine highest other patients (121..129) to the 1000 copies of 200.
        knots[^1].ShouldBe(((1000 * 200.0) + Enumerable.Range(121, 9).Sum()) / 1009, 1e-9);
        knots[0].ShouldBe(Enumerable.Range(100, 10).Average(), 1e-9);
    }

    [Fact]
    public void GivenFewerPatientsThanTheWindow_WhenWindowedKnotsTaken_ThenEveryKnotIsTheMeanOfAllValues()
    {
        // Arrange: the small-cell case, three patients against a window of ten.
        var sketch = new QuantileSketch(QuantileSketch.DefaultCapacity, patientsPerWindow: 10);
        sketch.Add(1, 1);
        sketch.Add(2, 2);
        sketch.Add(9, 3);
        sketch.Add(9, 3);

        // Act
        double[] knots = sketch.WindowedKnots(3);

        // Assert
        knots.ShouldBe([5.25, 5.25, 5.25]);
    }

    [Fact]
    public void GivenThirtyThreeDistinctValuesOnePerPatient_WhenWindowedKnotsTaken_ThenEachIsTheMeanOfTheTenNearestRanks()
    {
        // Arrange
        var sketch = new QuantileSketch(QuantileSketch.DefaultCapacity, patientsPerWindow: 10);
        for (int i = 1; i <= 33; i++)
        {
            sketch.Add(i, (ulong)i);
        }

        // Act / Assert
        sketch.WindowedKnots(4).ShouldBe([5.5, 11.5, 22.5, 28.5]);
    }

    [Fact]
    public void GivenValuesFarBeyondTheRest_WhenKeptWithinAMagnitude_ThenOnlyTheyAreLeftOut()
    {
        // Arrange: 2% of the values lie at 1000 and -1000, ten times beyond the others' reach, among more distinct values
        // than the sketch's capacity.
        var sketch = new QuantileSketch(capacity: 64, patientsPerWindow: 10);
        for (int i = 0; i < 10_000; i++)
        {
            sketch.Add(i % 100 == 0 ? 1000 : i % 100 == 1 ? -1000 : Math.Round((Uniform((ulong)i) * 200) - 100, 2), (ulong)(i / 50 % 400));
        }

        // Act
        QuantileSketch rest = sketch.WithinMagnitude(100);

        // Assert
        rest.Count.ShouldBe(9800);
        rest.Knots(2)[0].ShouldBeGreaterThanOrEqualTo(-100);
        rest.Knots(2)[^1].ShouldBeLessThanOrEqualTo(100);
        sketch.Count.ShouldBe(10_000, "WithinMagnitude leaves the sketch unchanged");
    }

    [Fact]
    public void GivenInvalidArguments_WhenUsed_ThenTheyAreRejected()
    {
        // Arrange
        var sketch = new QuantileSketch(QuantileSketch.DefaultCapacity);

        // Act / Assert
        Should.Throw<ArgumentOutOfRangeException>(() => new QuantileSketch(1));
        Should.Throw<ArgumentOutOfRangeException>(() => sketch.Add(double.NaN));
        Should.Throw<ArgumentOutOfRangeException>(() => sketch.Add(double.PositiveInfinity));
        Should.Throw<InvalidOperationException>(() => sketch.Knots(2));
        sketch.Add(1);
        Should.Throw<InvalidOperationException>(() => sketch.WindowedKnots(2), "a sketch without patient windows has no windowed knots");
    }

    // A uniform double in [0, 1) from the top 53 bits of a mixed counter.
    private static double Uniform(ulong i) => (StableHash.Mix(i + 1) >> 11) * (1.0 / (1UL << 53));

    // The linear interpolation between the order statistics around rank p * (n - 1) of sorted values.
    private static double ExactQuantile(double[] sorted, double p)
    {
        double rank = p * (sorted.Length - 1);
        int low = (int)rank;
        return low + 1 < sorted.Length ? sorted[low] + ((sorted[low + 1] - sorted[low]) * (rank - low)) : sorted[low];
    }
}
