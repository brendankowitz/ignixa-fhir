// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using Ignixa.FhirFakes.Determinism;
using Shouldly;
using Xunit.Abstractions;

namespace Ignixa.FhirFakes.Tests.Determinism;

/// <summary>
/// Measures <see cref="DeterministicMath"/> error in ULPs (units in the last place). Exp and Log are compared
/// with the platform libm, which is accurate to under 1 ULP on supported runtimes; Erf and NormalCdf
/// with a 28-digit <see cref="decimal"/> series; deep tails with 25-digit reference values computed
/// offline at 50-digit precision.
/// </summary>
public class DeterministicMathAccuracyTests(ITestOutputHelper output)
{
    private const int SweepPoints = 100_000;

    private const int ReferenceSweepPoints = 20_000;

    private const double Epsilon = 2.220446049250313e-16;

    private const decimal TwoOverSqrtPi = 1.1283791670955125738961589031m;

    private const decimal Sqrt2 = 1.4142135623730950488016887242m;

    // Both sides are within 1 ULP of the exact value, so they can sit at most 2 representable values apart.
    private const long LibmUlpBound = 2;

    // Measured maxima against 50-digit references (6x10^4 points each): Erf 1.25 ULP, NormalCdf 4.7 ULP,
    // NormalQuantile 2.8 ULP. The kernel is deterministic, so these bounds cannot flake across machines.
    private const double ErfUlpBound = 2;

    private const double NormalCdfUlpBound = 5;

    private const long NormalQuantileUlpBound = 3;

    // 2^0 .. 2^95, all exact in decimal's 96-bit mantissa.
    private static readonly decimal[] PowersOfTwo = [.. Enumerable.Range(0, 96).Select(e => Enumerable.Repeat(2m, e).Aggregate(1m, (a, b) => a * b))];

    [Fact]
    public void GivenWideRange_WhenExp_ThenWithinTwoUlpOfLibm() =>
        AssertWithinLibm("Exp", DeterministicMath.Exp, Math.Exp, Draw(1, SweepPoints, -745, 709.78));

    [Fact]
    public void GivenUnitRange_WhenExp_ThenWithinTwoUlpOfLibm() =>
        AssertWithinLibm("Exp", DeterministicMath.Exp, Math.Exp, Draw(2, SweepPoints, -1, 1));

    [Fact]
    public void GivenEveryBinade_WhenLog_ThenWithinTwoUlpOfLibm()
    {
        // Arrange: uniform over the bit patterns of positive finite doubles, subnormals included.
        double[] xs = Enumerable.Range(0, SweepPoints)
            .Select(i => BitConverter.Int64BitsToDouble((long)(KeyedRandom.NextUInt64(Key(3, i)) % 0x7FEFFFFFFFFFFFFFUL) + 1))
            .ToArray();

        // Act & Assert
        AssertWithinLibm("Log", DeterministicMath.Log, Math.Log, xs);
    }

    [Fact]
    public void GivenNearOne_WhenLog_ThenWithinTwoUlpOfLibm() =>
        AssertWithinLibm("Log", DeterministicMath.Log, Math.Log, Draw(4, SweepPoints, 0.5, 2));

    [Fact]
    public void GivenModerateRange_WhenErf_ThenWithinBoundOfDecimalSeries()
    {
        // Arrange: the 28-digit series loses about log10(e^(x^2)) digits to cancellation, still ample for |x| <= 4.5.
        double[] xs = [.. Draw(5, ReferenceSweepPoints, -4.5, 4.5), .. Draw(6, ReferenceSweepPoints / 4, 0.9, 1.1)];

        // Act & Assert
        AssertWithinReference("Erf", DeterministicMath.Erf, x => ErfReference(ToDecimal(x)), xs.Where(x => Math.Abs(x) >= 1e-4), ErfUlpBound);
    }

    [Fact]
    public void GivenModerateRange_WhenNormalCdf_ThenWithinBoundOfDecimalSeries()
    {
        // Arrange: outside [-3.5, 6.5] cancellation (1 + erf below, the series itself above) would eat the reference's precision.
        double[] xs = [.. Draw(7, ReferenceSweepPoints, -3.5, 6.5), .. Draw(8, ReferenceSweepPoints / 4, -1.5, -1.3)];

        // Act & Assert
        AssertWithinReference("NormalCdf", DeterministicMath.NormalCdf, x => 0.5m + (0.5m * ErfReference(ToDecimal(x) / Sqrt2)), xs, NormalCdfUlpBound);
    }

    [Theory]
    [InlineData(1e-300, "1.128379167095512602172316e-300")]
    [InlineData(0.25, "0.2763263901682369329850683")]
    [InlineData(0.5, "0.5204998778130465376827467")]
    [InlineData(0.9999999999999999, "0.8427007929497148232550305")]
    [InlineData(1.0, "0.8427007929497148693412206")]
    [InlineData(1.5, "0.9661051464753107270669763")]
    [InlineData(2.0, "0.9953222650189527341620693")]
    [InlineData(3.0, "0.9999779095030014145586272")]
    [InlineData(4.0, "0.9999999845827420997199811")]
    [InlineData(5.0, "0.999999999998462540205572")]
    [InlineData(5.9, "0.9999999999999999280959022")]
    [InlineData(5.95, "0.9999999999999999605663602")]
    public void GivenReferencePoint_WhenErf_ThenWithinBound(double x, string reference)
    {
        UlpDistance(DeterministicMath.Erf(x), Parse(reference)).ShouldBeLessThanOrEqualTo((long)ErfUlpBound);
        UlpDistance(DeterministicMath.Erf(-x), -Parse(reference)).ShouldBeLessThanOrEqualTo((long)ErfUlpBound);
    }

    [Theory]
    [InlineData(-38.0, "2.88542836006878430835097e-316")]
    [InlineData(-37.5, "4.605353009581954843827969e-308")]
    [InlineData(-30.0, "4.906713927148187059533809e-198")]
    [InlineData(-20.0, "2.753624118606233695075623e-89")]
    [InlineData(-10.0, "7.619853024160526065973343e-24")]
    [InlineData(-8.0, "6.220960574271784123515995e-16")]
    [InlineData(-5.0, "2.866515718791939116737523e-7")]
    [InlineData(-2.0, "0.02275013194817920720028264")]
    [InlineData(-1.4142135623730951, "0.07864960352514255114141256")]
    [InlineData(-1.414213562373095, "0.07864960352514258372927012")]
    [InlineData(-1.25, "0.1056497736668552576887728")]
    [InlineData(-0.5, "0.3085375387259868963622954")]
    [InlineData(0.75, "0.7733726476231318006729378")]
    [InlineData(1.4142135623730951, "0.9213503964748574488585874")]
    [InlineData(3.0, "0.9986501019683699054733482")]
    [InlineData(8.0, "0.9999999999999993779039426")]
    public void GivenReferencePoint_WhenNormalCdf_ThenWithinBound(double x, string reference) =>
        UlpDistance(DeterministicMath.NormalCdf(x), Parse(reference)).ShouldBeLessThanOrEqualTo((long)NormalCdfUlpBound);

    [Theory]
    [InlineData(1e-300, "-37.04709629936119923654704")]
    [InlineData(1e-200, "-30.20559417957964306312401")]
    [InlineData(1e-100, "-21.27345356096532429417952")]
    [InlineData(1e-50, "-14.93333753478848898065821")]
    [InlineData(1e-20, "-9.262340089798407579572095")]
    [InlineData(1e-10, "-6.361340902404056199100397")]
    [InlineData(1e-5, "-4.264890793922824610233749")]
    [InlineData(0.001, "-3.090232306167813535358005")]
    [InlineData(0.02425, "-1.972961051311884837602748")]
    [InlineData(0.07, "-1.475791028179170685608678")]
    [InlineData(0.3, "-0.5244005127080408159694544")]
    [InlineData(0.49, "-0.02506890825871105803269163")]
    [InlineData(0.975, "1.959963984540053855604431")]
    [InlineData(0.999, "3.090232306167813277758202")]
    [InlineData(1 - 1e-10, "6.361340889697421864155442")]
    public void GivenReferencePoint_WhenNormalQuantile_ThenWithinBound(double p, string reference) =>
        UlpDistance(DeterministicMath.NormalQuantile(p), Parse(reference)).ShouldBeLessThanOrEqualTo(NormalQuantileUlpBound);

    [Fact]
    public void GivenProbabilitiesDownTo1e300_WhenQuantileThenCdf_ThenRoundTripsWithinConditioning()
    {
        // Arrange
        double[] ps =
        [
            .. Enumerable.Range(1, 8 * 300).Select(k => Math.Pow(10, -k / 8.0)),
            .. Draw(9, ReferenceSweepPoints, 0, 1).Where(p => p > 0),
            .. Draw(10, ReferenceSweepPoints / 4, 0.4999, 0.5001),
            1e-300, 1e-10, 1 - 1e-10, Math.BitDecrement(1.0), 1.1102230246251565e-16,
        ];

        // Act
        double worstModerate = 0;
        double worstScaled = 0;
        foreach (double p in ps)
        {
            double x = DeterministicMath.NormalQuantile(p);
            double relative = Math.Abs(DeterministicMath.NormalCdf(x) - p) / p;

            // A 1-ULP change in x moves Phi(x) by about kappa ULPs, kappa = |x| phi(x) / Phi(x) (~x^2 in the
            // lower tail), so even a correctly rounded quantile can only round-trip to (kappa + 1) eps.
            double kappa = Math.Abs(x) * Math.Exp(-0.5 * x * x) / Math.Sqrt(2 * Math.PI) / Math.Min(p, 0.5);
            worstScaled = Math.Max(worstScaled, relative / ((kappa + 1) * Epsilon));
            if (p >= 1e-20)
            {
                worstModerate = Math.Max(worstModerate, relative);
            }
        }

        // Assert
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"round trip: worst relative {worstModerate:G3} for p >= 1e-20, worst scaled {worstScaled:G3}"));
        worstModerate.ShouldBeLessThan(1e-13);
        worstScaled.ShouldBeLessThan(4);
    }

    private void AssertWithinLibm(string name, Func<double, double> function, Func<double, double> libm, double[] xs)
    {
        long worst = 0;
        double worstX = 0;
        foreach (double x in xs)
        {
            long distance = UlpDistance(function(x), libm(x));
            if (distance > worst)
            {
                (worst, worstX) = (distance, x);
            }
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name}: worst {worst} ULP from libm at x = {worstX:R} over {xs.Length} points"));
        worst.ShouldBeLessThanOrEqualTo(LibmUlpBound, $"{name}({worstX:R})");
    }

    private void AssertWithinReference(string name, Func<double, double> function, Func<double, decimal> reference, IEnumerable<double> xs, double bound)
    {
        double worst = 0;
        double worstX = 0;
        int count = 0;
        foreach (double x in xs)
        {
            double actual = function(x);
            double ulps = (double)Math.Abs((ToDecimal(actual) - reference(x)) / UlpOf(actual));
            if (ulps > worst)
            {
                (worst, worstX) = (ulps, x);
            }

            count++;
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name}: worst {worst:F3} ULP at x = {worstX:R} over {count} points"));
        worst.ShouldBeLessThanOrEqualTo(bound, $"{name}({worstX:R})");
    }

    private static double[] Draw(ulong scope, int count, double lo, double hi) =>
        [.. Enumerable.Range(0, count).Select(i => lo + ((hi - lo) * KeyedRandom.Uniform(Key(scope, i))))];

    private static DrawKey Key(ulong scope, int slot) => new(Seed: 0x6D617468UL, Entity: 0, Stream: 0, Scope: scope, Slot: (ulong)slot);

    /// <summary>
    /// Maclaurin series of erf in <see cref="decimal"/>; accurate to about 1e-20 absolute for |x| &lt;= 4.5.
    /// </summary>
    private static decimal ErfReference(decimal x)
    {
        decimal x2 = x * x;
        decimal power = x;
        decimal sum = x;
        for (int n = 1; ; n++)
        {
            power = -power * x2 / n;
            decimal term = power / ((2 * n) + 1);
            sum += term;
            if (Math.Abs(term) < 1e-27m)
            {
                return sum * TwoOverSqrtPi;
            }
        }
    }

    /// <summary>
    /// Converts a normal double of magnitude at least 2^-43 to <see cref="decimal"/> with 28-digit
    /// precision (the built-in conversion keeps only 15 significant digits).
    /// </summary>
    private static decimal ToDecimal(double value)
    {
        long bits = BitConverter.DoubleToInt64Bits(value);
        long mantissa = (bits & 0xFFFFFFFFFFFFFL) | (1L << 52);
        decimal magnitude = mantissa / PowerOfTwo(BinaryShift(bits));
        return value < 0 ? -magnitude : magnitude;
    }

    private static decimal UlpOf(double value) => 1m / PowerOfTwo(BinaryShift(BitConverter.DoubleToInt64Bits(value)));

    private static int BinaryShift(long bits)
    {
        int shift = 1075 - (int)((bits >> 52) & 0x7FF);
        return shift is >= 0 and <= 95
            ? shift
            : throw new ArgumentOutOfRangeException(nameof(bits), shift, "Value outside the decimal-convertible range.");
    }

    private static decimal PowerOfTwo(int exponent) => PowersOfTwo[exponent];

    /// <summary>
    /// Counts representable doubles between two finite values of any sign.
    /// </summary>
    private static long UlpDistance(double a, double b) => Math.Abs(Ordered(a) - Ordered(b));

    private static long Ordered(double value)
    {
        long bits = BitConverter.DoubleToInt64Bits(value);
        return bits >= 0 ? bits : long.MinValue - bits;
    }

    private static double Parse(string value) => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
}
