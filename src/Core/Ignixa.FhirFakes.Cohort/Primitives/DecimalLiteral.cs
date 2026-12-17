// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Primitives;

/// <summary>
/// The text of a FHIR decimal: the exact digits of <see cref="Value"/>, or, with <see cref="FloatNoise"/>, the shortest
/// round-trip text of the double one binary step above it (<see cref="FaultValues.WithFloatNoise"/> of the nearest double), as a
/// computation in binary floating point leaves it: <c>12.3</c> is written <c>12.300000000000002</c>.
/// </summary>
/// <remarks>
/// The noisy text is the runtime's shortest round-trip formatting (<c>"R"</c>, invariant culture), an exact algorithm with
/// one result per double since .NET Core 3.0, so it is the same on every machine. Very large or small magnitudes use
/// exponent notation (<c>1.0000000000000002E-05</c>), which the FHIR decimal grammar allows. Zero has no noisy form: the
/// double above it is subnormal, nothing like float noise.
/// </remarks>
internal readonly record struct DecimalLiteral
{
    /// <summary>
    /// The longest output of <see cref="Format"/>: a noisy double's sign, 17 significant digits, point and exponent, e.g.
    /// <c>-1.7976931348623157E+308</c>, which is longer than any <see cref="ScaledDecimal"/>.
    /// </summary>
    public const int MaxFormattedLength = 24;

    private DecimalLiteral(ScaledDecimal value, bool floatNoise)
    {
        Value = value;
        FloatNoise = floatNoise;
    }

    /// <summary>The exact value; with <see cref="FloatNoise"/>, the value the noisy text approximates.</summary>
    public ScaledDecimal Value { get; }

    /// <summary>Whether the text carries binary floating-point noise instead of the exact digits.</summary>
    public bool FloatNoise { get; }

    public static implicit operator DecimalLiteral(ScaledDecimal value) => new(value, floatNoise: false);

    /// <summary>The noisy text of <paramref name="value"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is zero.</exception>
    public static DecimalLiteral WithFloatNoise(ScaledDecimal value)
    {
        ArgumentOutOfRangeException.ThrowIfZero(value.Units, nameof(value));
        return new(value, floatNoise: true);
    }

    /// <summary>Writes the text as ASCII and returns the bytes written.</summary>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is too small.</exception>
    public int Format(Span<byte> destination)
    {
        if (!FloatNoise)
        {
            return Value.Format(destination);
        }

        double noisy = FaultValues.WithFloatNoise(Value.ToDouble());
        return noisy.TryFormat(destination, out int written, "R", CultureInfo.InvariantCulture)
            ? written
            : throw new ArgumentException($"Formatting {noisy} needs more than the destination's {destination.Length} bytes.", nameof(destination));
    }
}
