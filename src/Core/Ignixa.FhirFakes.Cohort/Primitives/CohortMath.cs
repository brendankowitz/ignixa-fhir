// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Primitives;

/// <summary>
/// Exp, Log, Erf and the standard normal CDF and quantile, built only from correctly rounded IEEE-754
/// operations (<c>+ − × ÷</c>, <see cref="Math.Sqrt"/>, <see cref="Math.Abs"/>, bit casts and
/// comparisons), so every result is bit-identical on any machine and runtime. Platform libm functions
/// such as <c>Math.Exp</c> may differ in the last bit between platforms and are banned in this library.
/// </summary>
/// <remarks>
/// <para>
/// Every expression is evaluated in the order written; C# never contracts <c>a * b + c</c> into a
/// fused multiply-add, and no fused API is used. Results are frozen: changing any constant or the
/// order of any operation changes output bytes and needs an engine version bump.
/// </para>
/// <para>
/// Measured error against 50-digit references: <see cref="Exp"/> 0.65 ULP; <see cref="Log"/> 0.76 ULP;
/// <see cref="Erf"/> 1.25 ULP; <see cref="NormalCdf"/> 4.7 ULP relative, including the lower tail;
/// <see cref="NormalQuantile"/> 2.8 ULP for normal (non-subnormal) p. Results in the subnormal range
/// carry the precision loss inherent to subnormals.
/// </para>
/// </remarks>
internal static class CohortMath
{
    // ln 2 split for Cody-Waite reduction: Ln2Hi keeps 42 significant bits, so k * Ln2Hi is exact for |k| < 2^11.
    private const double Ln2Hi = 0.6931471805598903;

    private const double Ln2Lo = 5.497923018708371e-14;

    private const double InvLn2 = 1.4426950408889634;

    // Early-out bounds, slightly outside the true thresholds (ln(MaxValue) = 709.78, ln(2^-1075) = -745.13);
    // between them the final scaling overflows or underflows on its own.
    private const double ExpOverflowBound = 710.0;

    private const double ExpUnderflowBound = -746.0;

    private const double TwoTo54 = 18014398509481984.0;

    private const double TwoToMinus64 = 5.421010862427522e-20;

    private const double Sqrt2 = 1.4142135623730951;

    private const double InvSqrt2 = 0.7071067811865476;

    private const double InvSqrt2Pi = 0.3989422804014327;

    // erf(6) rounds to 1; the normal upper tail beyond 40 is far below the smallest subnormal.
    private const double ErfSaturation = 6.0;

    private const double UpperTailCutoff = 40.0;

    // Clearing 27 low mantissa bits leaves 26 significant bits, so the head squares exactly.
    private const long SplitMask = ~0x7FFFFFFL;

    // Acklam's rational estimate switches from the central to the tail form below this probability.
    private const double AcklamLowRegion = 0.02425;

    // Chebyshev (near-minimax) fit, degree 5 in t = r^2, of (r coth(r / 2) - 2) / r^2 on |r| <= 0.3466;
    // error 4e-20, derived for this library with 60-digit arithmetic.
    private static readonly double[] ExpCoefficients =
    [
        0.16666666666666666, -0.0027777777777777545, 6.613756613529993e-05, -1.653439072914736e-06,
        4.1752220132464114e-08, -1.0472468190589156e-09,
    ];

    // atanh series: 2 / (2n + 1) for n = 1..10; with |s| <= 0.1716 the truncation error is below 1e-18 relative.
    private static readonly double[] LogCoefficients =
    [
        0.6666666666666666, 0.4, 0.2857142857142857, 0.2222222222222222, 0.18181818181818182,
        0.15384615384615385, 0.13333333333333333, 0.11764705882352941, 0.10526315789473684, 0.09523809523809523,
    ];

    // Maclaurin series of erf(z) / z - 1 in w = z^2: (2/sqrt(pi) - 1), then (-1)^n (2/sqrt(pi)) / (n! (2n + 1))
    // for n = 1..19; for |z| <= 1 the truncation error is below 2e-20 relative.
    private static readonly double[] ErfCoefficients =
    [
        0.1283791670955126, -0.37612638903183754, 0.11283791670955126, -0.026866170645131252,
        0.005223977625442188, -0.0008548327023450853, 0.00012055332981789664, -1.492565035840625e-05,
        1.6462114365889248e-06, -1.6365844691234924e-07, 1.4807192815879218e-08, -1.2290555301717928e-09,
        9.422759064650411e-11, -6.7113668551641105e-12, 4.4632242632864775e-13, -2.7835162072109215e-14,
        1.6342614095367152e-15, -9.063970842808673e-17, 4.763348040515068e-18, -2.3784598852774293e-19,
    ];

    // P. J. Acklam's rational approximation of the normal quantile (relative error 1.15e-9), constant term first.
    private static readonly double[] AcklamCentralNumerator =
    [
        2.506628277459239e+00, -3.066479806614716e+01, 1.383577518672690e+02, -2.759285104469687e+02,
        2.209460984245205e+02, -3.969683028665376e+01,
    ];

    private static readonly double[] AcklamCentralDenominator =
    [
        1.0, -1.328068155288572e+01, 6.680131188771972e+01, -1.556989798598866e+02, 1.615858368580409e+02,
        -5.447609879822406e+01,
    ];

    private static readonly double[] AcklamTailNumerator =
    [
        2.938163982698783e+00, 4.374664141464968e+00, -2.549732539343734e+00, -2.400758277161838e+00,
        -3.223964580411365e-01, -7.784894002430293e-03,
    ];

    private static readonly double[] AcklamTailDenominator =
    [
        1.0, 3.754408661907416e+00, 2.445134137142996e+00, 3.224671290700398e-01, 7.784695709041462e-03,
    ];

    /// <summary>
    /// Returns e^x: 0 below -746 (and for -∞), +∞ above the overflow threshold, NaN for NaN.
    /// Scaling into the subnormal range adds a single rounding.
    /// </summary>
    public static double Exp(double x)
    {
        if (double.IsNaN(x))
        {
            return x;
        }

        if (x > ExpOverflowBound)
        {
            return double.PositiveInfinity;
        }

        if (x < ExpUnderflowBound)
        {
            return 0.0;
        }

        // x = k ln2 + r with |r| <= ln2 / 2, carried as hi - lo.
        double kd = x * InvLn2;
        long k = (long)(kd < 0 ? kd - 0.5 : kd + 0.5);
        double hi = x - (k * Ln2Hi);
        double lo = k * Ln2Lo;
        double r = hi - lo;

        // e^r = 1 + 2r / (R(r) - r) = 1 + hi - (lo - r c / (2 - c)) with R(r) = r coth(r / 2) = 2 + r^2 P(r^2).
        // 1 + hi is carried exactly as head + error (Fast2Sum, |hi| < 1) so only the final addition rounds
        // at the result's scale.
        double t = r * r;
        double c = r - (t * Horner(ExpCoefficients, t));
        double head = 1.0 + hi;
        double headError = hi - (head - 1.0);
        double y = head + (headError - (lo - ((r * c) / (2.0 - c))));
        return ScaleByPowerOfTwo(y, (int)k);
    }

    /// <summary>
    /// Returns ln x: −∞ for ±0, NaN for negative values and NaN, +∞ for +∞. Subnormal inputs are exact.
    /// </summary>
    public static double Log(double x)
    {
        if (!(x > 0))
        {
            return x == 0 ? double.NegativeInfinity : double.NaN;
        }

        if (x == double.PositiveInfinity)
        {
            return x;
        }

        // x = 2^k m with sqrt(2)/2 < m <= sqrt(2), m = 1 + f.
        long bits = BitConverter.DoubleToInt64Bits(x);
        int k = 0;
        if (bits < 0x0010000000000000L)
        {
            bits = BitConverter.DoubleToInt64Bits(x * TwoTo54);
            k = -54;
        }

        k += (int)(bits >> 52) - 1023;
        double m = BitConverter.Int64BitsToDouble((bits & 0x000FFFFFFFFFFFFFL) | 0x3FF0000000000000L);
        if (m > Sqrt2)
        {
            m *= 0.5;
            k++;
        }

        // ln(1 + f) = 2 atanh(s), s = f / (2 + f) = f - f^2/2 + s (f^2/2 + R); f is exact (Sterbenz).
        double f = m - 1.0;
        double s = f / (2.0 + f);
        double z = s * s;
        double series = z * Horner(LogCoefficients, z);
        double halfFSquared = 0.5 * f * f;
        double dk = k;
        return (dk * Ln2Hi) - ((halfFSquared - ((s * (halfFSquared + series)) + (dk * Ln2Lo))) - f);
    }

    /// <summary>
    /// Returns the error function: odd, ±1 for |x| >= 6, NaN for NaN.
    /// </summary>
    public static double Erf(double x)
    {
        if (double.IsNaN(x))
        {
            return x;
        }

        double a = Math.Abs(x);
        if (a < 1.0)
        {
            return x + (x * Horner(ErfCoefficients, x * x));
        }

        // erf(a) = 1 - erfc(a) = 1 - 2 Q(sqrt(2) a); erfc(a) <= 0.16 here, so the subtraction is benign.
        double value = a >= ErfSaturation ? 1.0 : 1.0 - (2.0 * UpperTail(Sqrt2 * a));
        return x < 0 ? -value : value;
    }

    /// <summary>
    /// Returns Φ(x), the standard normal CDF, with relative accuracy in the lower tail down to the
    /// subnormal range; 0 for −∞, 1 for +∞, NaN for NaN.
    /// </summary>
    public static double NormalCdf(double x)
    {
        if (double.IsNaN(x))
        {
            return x;
        }

        // Tails use the Mills ratio directly in x: forming 0.5 (1 + erf(x / sqrt 2)) would cancel to zero,
        // and rounding x / sqrt 2 alone costs ~x^2 ULPs.
        if (x <= -Sqrt2)
        {
            return UpperTail(-x);
        }

        if (x >= Sqrt2)
        {
            return 1.0 - UpperTail(x);
        }

        if (x < 0)
        {
            // 0.5 erfc(z) with erfc(z) = (1 - z) - z P(z^2); 1 - z is exact for z in [0.5, 1].
            double z = -x * InvSqrt2;
            return 0.5 * ((1.0 - z) - (z * Horner(ErfCoefficients, z * z)));
        }

        return 0.5 + CentralMass(x);
    }

    /// <summary>
    /// Returns Φ⁻¹(p) for p in the open interval (0, 1): Acklam's estimate refined by one Halley step.
    /// For subnormal p the result is accurate to about 1e-9 relative only.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="p"/> is not in (0, 1), or is NaN.</exception>
    public static double NormalQuantile(double p)
    {
        if (!(p > 0.0 && p < 1.0))
        {
            throw new ArgumentOutOfRangeException(nameof(p), p, "p must lie in the open interval (0, 1).");
        }

        // Work in the lower half, where Phi has full relative precision; 1 - p is exact for p >= 0.5.
        double q = p <= 0.5 ? p : 1.0 - p;
        double x = AcklamLowerHalf(q);

        // Near the centre Phi(x) - q would lose x's relative precision to the 0.5 offset, so both sides
        // are measured from 0.5 instead (q - 0.5 is exact for q >= 0.25).
        double residual = x > -Sqrt2 ? CentralMass(x) - (q - 0.5) : UpperTail(-x) - q;
        double u = residual / (InvSqrt2Pi * Exp(-0.5 * x * x));
        x -= u / (1.0 + (0.5 * x * u));
        return p <= 0.5 ? x : -x;
    }

    /// <summary>
    /// Φ(x) − ½ for |x| &lt; √2, as ½ erf(x / √2) from the series.
    /// </summary>
    private static double CentralMass(double x)
    {
        double z = x * InvSqrt2;
        return 0.5 * (z + (z * Horner(ErfCoefficients, z * z)));
    }

    /// <summary>
    /// Q(t) = 1 − Φ(t) for t >= √2, as φ(t) times the Mills ratio.
    /// </summary>
    private static double UpperTail(double t)
    {
        if (t > UpperTailCutoff)
        {
            return 0.0;
        }

        // Mills ratio R(t) = t / (t^2 + 1 - 1*2 / (t^2 + 5 - 3*4 / (t^2 + 9 - ...))), the even contraction of
        // Laplace's continued fraction, evaluated backwards. The depth keeps truncation below 2e-18 relative.
        double t2 = t * t;
        int depth = 8 + (int)(224.0 / t2);
        double d = t2 + ((4 * depth) + 1);
        for (int i = depth; i >= 1; i--)
        {
            d = t2 + ((4 * i) - 3) - (((2 * i) - 1) * (2 * i) / d);
        }

        double millsRatio = t / d;

        // phi(t) = e^(-t^2/2) / sqrt(2 pi) with t = head + tail and head^2 exact, so the large exponent
        // carries no rounding error: e^(-t^2/2) = e^(-head^2/2) e^(-tail (t + head) / 2).
        double head = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(t) & SplitMask);
        double tail = t - head;
        return millsRatio * InvSqrt2Pi * Exp(-0.5 * tail * (t + head)) * Exp(-0.5 * (head * head));
    }

    private static double AcklamLowerHalf(double q)
    {
        if (q < AcklamLowRegion)
        {
            double r = Math.Sqrt(-2.0 * Log(q));
            return Horner(AcklamTailNumerator, r) / Horner(AcklamTailDenominator, r);
        }

        double u = q - 0.5;
        double w = u * u;
        return Horner(AcklamCentralNumerator, w) * u / Horner(AcklamCentralDenominator, w);
    }

    /// <summary>
    /// Returns y 2^k for k in [-1076, 1024], rounding once even when the result is subnormal.
    /// </summary>
    private static double ScaleByPowerOfTwo(double y, int k)
    {
        if (k < -1022)
        {
            // 2^k itself may be unrepresentable; scaling by 2^(k + 64) first stays exact (normal range).
            return y * PowerOfTwo(k + 64) * TwoToMinus64;
        }

        if (k > 1023)
        {
            return y * 2.0 * PowerOfTwo(k - 1);
        }

        return y * PowerOfTwo(k);
    }

    private static double PowerOfTwo(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);

    /// <summary>
    /// Evaluates c[0] + x (c[1] + x (c[2] + ...)).
    /// </summary>
    private static double Horner(ReadOnlySpan<double> coefficients, double x)
    {
        double acc = coefficients[^1];
        for (int i = coefficients.Length - 2; i >= 0; i--)
        {
            acc = coefficients[i] + (x * acc);
        }

        return acc;
    }
}
