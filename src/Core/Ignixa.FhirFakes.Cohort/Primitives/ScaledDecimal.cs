// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Primitives;

/// <summary>
/// A decimal value held as <c>Units × 10^-Scale</c> and written as exact ASCII digits, so emitted
/// numbers never depend on culture or on the runtime's floating-point formatting.
/// </summary>
/// <remarks>
/// <see cref="Format"/> always writes exactly <see cref="Scale"/> fractional digits and never
/// writes <c>-0</c>: <see cref="Units"/> is an integer, so a value that rounds to zero has no sign.
/// </remarks>
internal readonly record struct ScaledDecimal(long Units, byte Scale)
{
    public const byte MaxScale = 18;

    /// <summary>
    /// The longest output of <see cref="Format"/>: sign, 19 digits and a point, e.g.
    /// <c>-9.223372036854775808</c> for <see cref="long.MinValue"/> units at scale 18.
    /// </summary>
    public const int MaxFormattedLength = 21;

    // 2^63, exactly representable; every double of smaller magnitude converts to long exactly. NaN fits nowhere.
    private const double Int64Bound = 9223372036854775808.0;

    // Every power of ten through 1e22 is exactly representable as a double.
    private static readonly double[] PowersOfTen =
    [
        1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15, 1e16, 1e17, 1e18,
    ];

    public byte Scale { get; } = Scale <= MaxScale
        ? Scale
        : throw new ArgumentOutOfRangeException(nameof(Scale), Scale, $"Scale must be at most {MaxScale}.");

    /// <summary>
    /// Rounds <paramref name="value"/> to <paramref name="scale"/> fractional digits, half away from
    /// zero on the correctly rounded product <c>value × 10^scale</c>. Because that product is a
    /// double, a value whose binary form sits just below a midpoint (e.g. 1.005 at scale 2) rounds down.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not finite or does
    /// not fit in <see cref="long"/> units, or <paramref name="scale"/> exceeds <see cref="MaxScale"/>.</exception>
    public static ScaledDecimal Round(double value, byte scale)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Value must be finite.");
        }

        if (scale > MaxScale)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, $"Scale must be at most {MaxScale}.");
        }

        double units = Math.Round(value * PowersOfTen[scale], MidpointRounding.AwayFromZero);
        if (!FitsInUnits(units))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, $"Value does not fit in Int64 units at scale {scale}.");
        }

        return new ScaledDecimal((long)units, scale);
    }

    /// <summary>
    /// Rounds like <see cref="Round"/>, returning <see langword="false"/> instead of throwing when <paramref name="value"/>
    /// is not finite or does not fit in <see cref="long"/> units at <paramref name="scale"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="scale"/> exceeds <see cref="MaxScale"/>.</exception>
    public static bool TryRound(double value, byte scale, out ScaledDecimal result)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(scale, MaxScale);
        double units = Math.Round(value * PowersOfTen[scale], MidpointRounding.AwayFromZero);
        bool fits = FitsInUnits(units);
        result = fits ? new ScaledDecimal((long)units, scale) : default;
        return fits;
    }

    /// <summary>
    /// The double nearest the value when <see cref="Units"/> is below 2^53 in magnitude: the correctly rounded quotient of
    /// the (correctly rounded) units and the exact power of ten, so the same on every machine.
    /// </summary>
    public double ToDouble() => Units / PowersOfTen[Scale];

    /// <summary>Compares the values exactly, whatever their scales: negative, zero or positive as this value is below, equal to or above <paramref name="other"/>.</summary>
    public int CompareTo(ScaledDecimal other) =>
        Scale == other.Scale ? Units.CompareTo(other.Units) : ToDecimal().CompareTo(other.ToDecimal());

    // Exact: 64 bits of magnitude and a scale of at most 18 fit System.Decimal's 96 bits and scale of 28.
    private decimal ToDecimal()
    {
        ulong magnitude = Units < 0 ? unchecked((ulong)-Units) : (ulong)Units;
        return new decimal((int)(uint)magnitude, (int)(uint)(magnitude >> 32), 0, Units < 0, Scale);
    }

    /// <summary>
    /// Writes the value as ASCII (<c>-</c>, digits, and a <c>.</c> when <see cref="Scale"/> is
    /// positive) and returns the bytes written.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is too small.</exception>
    public int Format(Span<byte> destination)
    {
        bool negative = Units < 0;
        ulong magnitude = negative ? unchecked((ulong)-Units) : (ulong)Units;

        int integerDigits = Math.Max(CountDigits(magnitude) - Scale, 1);
        int length = (negative ? 1 : 0) + integerDigits + (Scale > 0 ? 1 + Scale : 0);
        if (destination.Length < length)
        {
            throw new ArgumentException($"Formatting {this} needs {length} bytes but the destination has {destination.Length}.", nameof(destination));
        }

        int position = length;
        for (int i = 0; i < Scale; i++)
        {
            destination[--position] = (byte)('0' + (int)(magnitude % 10));
            magnitude /= 10;
        }

        if (Scale > 0)
        {
            destination[--position] = (byte)'.';
        }

        do
        {
            destination[--position] = (byte)('0' + (int)(magnitude % 10));
            magnitude /= 10;
        }
        while (magnitude != 0);

        if (negative)
        {
            destination[0] = (byte)'-';
        }

        return length;
    }

    private static bool FitsInUnits(double units) => units < Int64Bound && units >= -Int64Bound;

    private static int CountDigits(ulong value)
    {
        int digits = 1;
        while (value >= 10)
        {
            value /= 10;
            digits++;
        }

        return digits;
    }
}
