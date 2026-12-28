// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Determinism;

public class DeterministicMathTests
{
    private const int PointsPerFunction = 200;

    private const double Sqrt2 = 1.4142135623730951;

    private const double MinNormal = 2.2250738585072014e-308;

    [Theory]
    [InlineData(1.0, 2.718281828459045)]
    [InlineData(0.0, 1.0)]
    public void GivenX_WhenExp_ThenWithinRelative1e14(double x, double e) => Rel(DeterministicMath.Exp(x), e).ShouldBeLessThan(1e-14);

    [Theory]
    [InlineData(2.0, 0.6931471805599453)]
    [InlineData(1.0, 0.0)]
    public void GivenX_WhenLog_ThenWithinTolerance(double x, double e) => Abs(DeterministicMath.Log(x), e).ShouldBeLessThan(1e-14);

    [Fact]
    public void GivenOne_WhenErf_ThenKnown() => Rel(DeterministicMath.Erf(1.0), 0.8427007929497149).ShouldBeLessThan(1e-14);

    [Fact]
    public void GivenZero_WhenErfAndCdf_ThenExact()
    {
        DeterministicMath.Erf(0).ShouldBe(0.0);
        DeterministicMath.NormalCdf(0).ShouldBe(0.5);
    }

    [Fact]
    public void GivenP975_WhenQuantile_ThenKnown() => DeterministicMath.NormalQuantile(0.975).ShouldBe(1.959963984540054, 1e-9);

    [Fact]
    public void GivenHalf_WhenQuantile_ThenZero() => DeterministicMath.NormalQuantile(0.5).ShouldBe(0.0, 1e-15);

    [Fact]
    public void GivenZero_WhenLog_ThenNegativeInfinity() => DeterministicMath.Log(0).ShouldBe(double.NegativeInfinity);

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.0)]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    [InlineData(double.NaN)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.PositiveInfinity)]
    public void GivenOutOfRange_WhenQuantile_ThenThrows(double p) => Should.Throw<ArgumentOutOfRangeException>(() => DeterministicMath.NormalQuantile(p));

    [Theory]
    [InlineData(double.PositiveInfinity, double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity, 0.0)]
    [InlineData(710.0, double.PositiveInfinity)]
    [InlineData(709.7827128933841, double.PositiveInfinity)]
    [InlineData(-746.0, 0.0)]
    [InlineData(-745.2, 0.0)]
    [InlineData(-745.0, double.Epsilon)]
    public void GivenExtremeX_WhenExp_ThenSaturates(double x, double expected) => DeterministicMath.Exp(x).ShouldBe(expected);

    [Fact]
    public void GivenLargestFiniteResult_WhenExp_ThenFinite() => double.IsFinite(DeterministicMath.Exp(709.782712893384)).ShouldBeTrue();

    [Theory]
    [InlineData(-0.0, double.NegativeInfinity)]
    [InlineData(double.PositiveInfinity, double.PositiveInfinity)]
    [InlineData(double.Epsilon, -744.4400719213812)]
    [InlineData(MinNormal, -708.3964185322641)]
    [InlineData(double.MaxValue, 709.782712893384)]
    public void GivenEdgeX_WhenLog_ThenIeeeResult(double x, double expected) => DeterministicMath.Log(x).ShouldBe(expected);

    [Theory]
    [InlineData(-1.0)]
    [InlineData(-double.Epsilon)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.NaN)]
    public void GivenNegativeOrNaN_WhenLog_ThenNaN(double x) => double.IsNaN(DeterministicMath.Log(x)).ShouldBeTrue();

    [Fact]
    public void GivenNaN_WhenEvaluated_ThenNaN()
    {
        double.IsNaN(DeterministicMath.Exp(double.NaN)).ShouldBeTrue();
        double.IsNaN(DeterministicMath.Erf(double.NaN)).ShouldBeTrue();
        double.IsNaN(DeterministicMath.NormalCdf(double.NaN)).ShouldBeTrue();
    }

    [Theory]
    [InlineData(6.0, 1.0)]
    [InlineData(-6.0, -1.0)]
    [InlineData(double.PositiveInfinity, 1.0)]
    [InlineData(double.NegativeInfinity, -1.0)]
    public void GivenLargeMagnitude_WhenErf_ThenSaturatesToSign(double x, double expected) => DeterministicMath.Erf(x).ShouldBe(expected);

    [Theory]
    [InlineData(double.NegativeInfinity, 0.0)]
    [InlineData(-40.5, 0.0)]
    [InlineData(double.PositiveInfinity, 1.0)]
    [InlineData(9.0, 1.0)]
    public void GivenLargeMagnitude_WhenNormalCdf_ThenSaturates(double x, double expected) => DeterministicMath.NormalCdf(x).ShouldBe(expected);

    [Fact]
    public void GivenNegativeZero_WhenErf_ThenSignPreserved() => double.IsNegative(DeterministicMath.Erf(-0.0)).ShouldBeTrue();

    [Fact]
    public void GivenGrid_WhenErfEvaluatedAtNegatedX_ThenExactlyOdd()
    {
        // Act
        List<double> asymmetric = Linear(-7, 7, 2001).Where(x => DeterministicMath.Erf(-x) != -DeterministicMath.Erf(x)).ToList();

        // Assert
        asymmetric.ShouldBeEmpty();
    }

    [Fact]
    public void GivenUpperHalfP_WhenQuantile_ThenExactNegationOfComplement()
    {
        // Arrange: 1 - p is exact for p in [0.5, 1), so the two calls see the same lower-half probability.
        double[] ps = [.. Linear(0.5, 1, 1001), Math.BitDecrement(1.0), 1 - 1e-10];

        // Act
        List<double> mismatched = ps.Where(p => DeterministicMath.NormalQuantile(p) != -DeterministicMath.NormalQuantile(1 - p)).ToList();

        // Assert
        mismatched.ShouldBeEmpty();
    }

    [Fact]
    public void GivenIncreasingP_WhenQuantile_ThenNonDecreasing()
    {
        // Arrange
        double[] ps = Linear(0, 1, 20001);

        // Act
        double[] xs = ps.Select(DeterministicMath.NormalQuantile).ToArray();

        // Assert
        Enumerable.Range(1, xs.Length - 1).Where(i => xs[i] < xs[i - 1]).ShouldBeEmpty();
    }

    [Fact]
    public void GivenSubnormalP_WhenQuantile_ThenFiniteAndNearExact()
    {
        // Act
        double x = DeterministicMath.NormalQuantile(double.Epsilon);

        // Assert: subnormal p carries few significant bits, so only the estimate's accuracy is promised.
        x.ShouldBe(-38.467405617144344, 1e-6);
    }

    [Fact]
    public void GivenWarmKernel_WhenEvaluated_ThenAllocatesNothing()
    {
        // Arrange
        double[] xs = Linear(-3, 3, 1000);
        double sink = Evaluate(xs);
        long before = GC.GetAllocatedBytesForCurrentThread();

        // Act
        sink += Evaluate(xs);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Assert
        double.IsNaN(sink).ShouldBeFalse();
        allocated.ShouldBe(0);

        static double Evaluate(double[] xs)
        {
            double sum = 0;
            foreach (double x in xs)
            {
                sum += DeterministicMath.Exp(x) + DeterministicMath.Log(x + 4) + DeterministicMath.Erf(x) + DeterministicMath.NormalCdf(x)
                    + DeterministicMath.NormalQuantile((x + 3.5) / 7);
            }

            return sum;
        }
    }

    [Fact]
    public void GivenGrid_WhenEvaluated_ThenBitPatternsMatchGolden()
    {
        // Arrange
        var text = new StringBuilder();

        // Act
        foreach ((string name, Func<double, double> function, double[] xs) in Grid())
        {
            xs.Length.ShouldBe(PointsPerFunction, $"{name} grid size");
            foreach (double x in xs)
            {
                text.Append(CultureInfo.InvariantCulture, $"{name} {Hex(x)} {Hex(function(x))}\n");
            }
        }

        // Assert
        Encoding.UTF8.GetString(File.ReadAllBytes(GoldenPath("golden-math-grid.txt"))).ShouldBe(text.ToString());
    }

    private static IEnumerable<(string Name, Func<double, double> Function, double[] Xs)> Grid()
    {
        double ln2Half = 0.34657359027997264;
        yield return ("exp", DeterministicMath.Exp, Fill(
            [
                0.0, -0.0, 1.0, -1.0, ln2Half, -ln2Half, Math.BitIncrement(ln2Half), 1e-300, -1e-300, 700.0, -700.0,
                709.782712893384, 709.7827128933841, 710.0, -708.3964185322641, -708.4, -745.1332191019411,
                -745.1332191019412, -745.0, -745.5, -746.0, -746.1, double.MaxValue, double.MinValue,
                double.PositiveInfinity, double.NegativeInfinity, double.NaN,
            ],
            count => Linear(-746, 710, count)));

        yield return ("log", DeterministicMath.Log, Fill(
            [
                0.0, -0.0, -1.0, double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.Epsilon,
                MinNormal, Math.BitDecrement(MinNormal), double.MaxValue, 1.0, Math.BitDecrement(1.0),
                Math.BitIncrement(1.0), 2.0, 0.5, Sqrt2, Math.BitIncrement(Sqrt2), Math.BitDecrement(Sqrt2),
                0.7071067811865476, 10.0, 1e-300, 1e300,
            ],
            count => [.. BitPatternSpread(double.Epsilon, double.MaxValue, count / 2), .. Linear(0.5, 2, count - (count / 2))]));

        yield return ("erf", DeterministicMath.Erf, Fill(
            [
                0.0, -0.0, 1.0, -1.0, Math.BitDecrement(1.0), -Math.BitDecrement(1.0), 6.0, -6.0,
                Math.BitDecrement(6.0), 5.9, 1e-300, -1e-300, 2.0, 0.5, 3.0, double.NaN, double.PositiveInfinity,
                double.NegativeInfinity,
            ],
            count => Linear(-6.5, 6.5, count)));

        yield return ("normalCdf", DeterministicMath.NormalCdf, Fill(
            [
                0.0, -0.0, Sqrt2, -Sqrt2, Math.BitIncrement(-Sqrt2), Math.BitDecrement(Sqrt2), -40.0,
                Math.BitDecrement(-40.0), -38.5, -37.5, 8.3, 9.0, double.MinValue, double.MaxValue, double.NaN,
                double.PositiveInfinity, double.NegativeInfinity,
            ],
            count => Linear(-39, 9, count)));

        yield return ("normalQuantile", DeterministicMath.NormalQuantile, Fill(
            [
                double.Epsilon, MinNormal, 1e-300, 1e-10, 0.02425, Math.BitDecrement(0.02425), 0.07864960352514255,
                0.5, Math.BitDecrement(0.5), Math.BitIncrement(0.5), 0.975, 0.025, 1 - 1e-10, Math.BitDecrement(1.0),
                1.1102230246251565e-16,
            ],
            count => [.. BitPatternSpread(double.Epsilon, 0.5, count / 2), .. Linear(0, 1, count - (count / 2))]));
    }

    private static double[] Fill(double[] edges, Func<int, double[]> spread) => [.. edges, .. spread(PointsPerFunction - edges.Length)];

    /// <summary>
    /// Returns <paramref name="count"/> points strictly inside (lo, hi) at cell midpoints, so no point
    /// lands on a suspiciously round value.
    /// </summary>
    private static double[] Linear(double lo, double hi, int count) =>
        [.. Enumerable.Range(0, count).Select(i => lo + ((hi - lo) * (i + 0.5) / count))];

    /// <summary>
    /// Spreads points evenly over the IEEE bit patterns between two positive doubles, covering every
    /// binade from subnormals upward.
    /// </summary>
    private static double[] BitPatternSpread(double lo, double hi, int count)
    {
        long loBits = BitConverter.DoubleToInt64Bits(lo);
        long step = (BitConverter.DoubleToInt64Bits(hi) - loBits) / count;
        return [.. Enumerable.Range(0, count).Select(i => BitConverter.Int64BitsToDouble(loBits + (step / 2) + (step * i)))];
    }

    private static string Hex(double value) =>
        unchecked((ulong)BitConverter.DoubleToInt64Bits(value)).ToString("x16", CultureInfo.InvariantCulture);

    private static double Rel(double actual, double expected) => Math.Abs(actual - expected) / Math.Abs(expected);

    private static double Abs(double actual, double expected) => Math.Abs(actual - expected);

    private static string GoldenPath(string name, [CallerFilePath] string testFile = "") =>
        Path.Combine(Path.GetDirectoryName(testFile)!, "Goldens", name);
}
