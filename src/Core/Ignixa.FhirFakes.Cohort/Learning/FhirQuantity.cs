// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Reads the numeric value and unit of an observation's quantities, and how the catalogued value and unit faults show in
/// them (<see cref="DataQuality.FaultKind"/>): a sentinel is the authored placeholder number <see cref="LeafFaults.Sentinel"/>,
/// float noise is a number written with <see cref="NoiseDigits"/> or more significant digits (a short decimal one binary
/// step off, which no instrument reports), and a unit is keyed by its UCUM code when it carries a known one.
/// </summary>
internal static class FhirQuantity
{
    /// <summary>The significant digits from which a written number is float noise: a double one step from a decimal of at
    /// most 14 digits needs 15 to 17 to round-trip.</summary>
    public const int NoiseDigits = 15;

    // Noise is snapped back by rounding to one digit fewer than it starts at.
    private const string SnapFormat = "G14";

    private static readonly double Sentinel = LeafFaults.Sentinel.ToDouble();

    private static readonly string[] RangeBounds = ["low", "high"];

    /// <summary>
    /// Gets a measurement as the value analyzers learn it: <c>valueQuantity.value</c> when it is a finite number that is not
    /// the catalogued sentinel, with float noise snapped back to the value it approximates (<paramref name="noisy"/>).
    /// Implausible readings are not recognised here: they are known only once every value of the item has been seen
    /// (<see cref="FaultCensus.PlausibleBound"/>).
    /// </summary>
    public static bool TryMeasurement(JsonElement resource, out JsonElement quantity, out double value, out bool noisy)
    {
        quantity = resource.TryGetProperty("valueQuantity", out JsonElement found) ? found : default;
        return TryMeasurement(quantity, out value, out bool sentinel, out noisy) && !sentinel;
    }

    /// <summary>
    /// Reads the value of <paramref name="quantity"/> (a <c>valueQuantity</c>, or <c>default</c> when absent): false when
    /// it has no finite number; else whether it is the catalogued sentinel and, when it is not, whether it carries float
    /// noise, with <paramref name="value"/> snapped back.
    /// </summary>
    public static bool TryMeasurement(JsonElement quantity, out double value, out bool sentinel, out bool noisy)
    {
        value = 0;
        sentinel = false;
        noisy = false;
        if (quantity.ValueKind != JsonValueKind.Object || !quantity.TryGetProperty("value", out JsonElement number)
            || number.ValueKind != JsonValueKind.Number || !number.TryGetDouble(out value) || !double.IsFinite(value))
        {
            return false;
        }

        sentinel = IsSentinel(value);
        if (!sentinel && HasFloatNoise(JsonMarshal.GetRawUtf8Value(number)))
        {
            noisy = true;
            value = Snap(value);
        }

        return true;
    }

    /// <summary>Whether <paramref name="value"/> is the catalogued sentinel, however it is written.</summary>
    public static bool IsSentinel(double value) => value == Sentinel;

    /// <summary>Whether a JSON number's UTF-8 text carries float noise: <see cref="NoiseDigits"/> or more significant digits.</summary>
    public static bool HasFloatNoise(ReadOnlySpan<byte> number)
    {
        int exponentAt = number.IndexOfAny((byte)'e', (byte)'E');
        ReadOnlySpan<byte> mantissa = exponentAt < 0 ? number : number[..exponentAt];
        int first = -1;
        int last = -1;
        int digits = 0;
        foreach (byte character in mantissa)
        {
            if (character is < (byte)'0' or > (byte)'9')
            {
                continue;
            }

            if (character != (byte)'0')
            {
                first = first < 0 ? digits : first;
                last = digits;
            }

            digits++;
        }

        return first >= 0 && last - first + 1 >= NoiseDigits;
    }

    /// <summary>The value a noisy double approximates: rounded to one significant digit fewer than noise needs.</summary>
    public static double Snap(double value) =>
        double.Parse(value.ToString(SnapFormat, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>
    /// Gets the unit of the resource's quantities, which share one spelling: that of <c>valueQuantity</c>, else of the first
    /// reference range's <c>low</c>, else its <c>high</c>. False when the resource has none of them. <paramref name="text"/>
    /// is the <c>unit</c> text (null when absent, a missing unit); <paramref name="code"/> is the <c>code</c> when the
    /// quantity's <c>system</c> is UCUM and the code is a known UCUM code (<see cref="Ucum.Known"/>), else null.
    /// </summary>
    public static bool TryUnit(JsonElement resource, out string? text, out string? code) => TryUnit(
        resource.TryGetProperty("valueQuantity", out JsonElement quantity) ? quantity : default,
        resource.TryGetProperty("referenceRange", out JsonElement ranges) ? ranges : default,
        out text,
        out code);

    /// <summary>As <see cref="TryUnit(JsonElement, out string?, out string?)"/>, from a resource's <c>valueQuantity</c> and
    /// <c>referenceRange</c> (each <c>default</c> when absent).</summary>
    public static bool TryUnit(JsonElement valueQuantity, JsonElement referenceRange, out string? text, out string? code)
    {
        text = null;
        code = null;
        if (!TryQuantity(valueQuantity, referenceRange, out JsonElement quantity))
        {
            return false;
        }

        text = FhirReference.StringProperty(quantity, "unit");
        code = FhirReference.StringProperty(quantity, "system") == Ucum.System && FhirReference.StringProperty(quantity, "code") is { } ucum && Ucum.IsCode(ucum)
            ? ucum
            : null;
        return true;
    }

    /// <summary>
    /// The key a measured item's unit is learned under: its known UCUM code, which a variant spelling of the text keeps,
    /// else its text; null when it has neither.
    /// </summary>
    public static string? UnitKey(string? text, string? code) => code ?? (text is { Length: > 0 } ? text : null);

    private static bool TryQuantity(JsonElement valueQuantity, JsonElement ranges, out JsonElement quantity)
    {
        if (valueQuantity.ValueKind == JsonValueKind.Object)
        {
            quantity = valueQuantity;
            return true;
        }

        if (ranges.ValueKind == JsonValueKind.Array && ranges.GetArrayLength() > 0 && ranges[0].ValueKind == JsonValueKind.Object)
        {
            foreach (string bound in RangeBounds)
            {
                if (ranges[0].TryGetProperty(bound, out quantity) && quantity.ValueKind == JsonValueKind.Object)
                {
                    return true;
                }
            }
        }

        quantity = default;
        return false;
    }
}
