// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.DataQuality;

/// <summary>
/// The spellings <see cref="FaultKind.UnitVariant"/> writes in place of a UCUM unit: authored case and spelling variants
/// for common laboratory and vital-sign UCUM units (as entered by hand or exported by other systems), and for any other unit its
/// all-upper and all-lower case forms. Every variant is non-empty and differs from its unit; a unit with no variant (one
/// without letters that is not authored) cannot carry the fault.
/// </summary>
public static class UnitVariants
{
    private static readonly IReadOnlyList<string> GramsPerDeciliter = Array.AsReadOnly<string>(["G/DL", "g/dl", "gm/dL"]);
    private static readonly IReadOnlyList<string> MilligramsPerDeciliter = Array.AsReadOnly<string>(["MG/DL", "mg/dl"]);
    private static readonly IReadOnlyList<string> MillimolesPerLiter = Array.AsReadOnly<string>(["MMOL/L", "mmol/l"]);
    private static readonly IReadOnlyList<string> Percent = Array.AsReadOnly<string>(["percent", "pct"]);
    private static readonly IReadOnlyList<string> ThousandsPerMicroliter = Array.AsReadOnly<string>(["K/uL", "10^3/uL", "x10E3/uL"]);
    private static readonly IReadOnlyList<string> MillionsPerMicroliter = Array.AsReadOnly<string>(["M/uL", "10^6/uL", "x10E6/uL"]);
    private static readonly IReadOnlyList<string> Femtoliters = Array.AsReadOnly<string>(["fl", "FL"]);
    private static readonly IReadOnlyList<string> Picograms = Array.AsReadOnly<string>(["PG"]);
    private static readonly IReadOnlyList<string> Seconds = Array.AsReadOnly<string>(["sec", "seconds"]);
    private static readonly IReadOnlyList<string> Inr = Array.AsReadOnly<string>(["INR", "ratio"]);
    private static readonly IReadOnlyList<string> UnitsPerLiter = Array.AsReadOnly<string>(["IU/L", "u/L", "units/L"]);
    private static readonly IReadOnlyList<string> Ph = Array.AsReadOnly<string>(["pH", "units"]);
    private static readonly IReadOnlyList<string> MillimetersOfMercury = Array.AsReadOnly<string>(["mmHg", "mm Hg"]);
    private static readonly IReadOnlyList<string> PerMinute = Array.AsReadOnly<string>(["bpm", "per min", "/MIN"]);
    private static readonly IReadOnlyList<string> Celsius = Array.AsReadOnly<string>(["C", "degC", "deg C"]);
    private static readonly IReadOnlyList<string> Score = Array.AsReadOnly<string>(["score", "points"]);
    private static readonly IReadOnlyList<string> LitersPerMinute = Array.AsReadOnly<string>(["l/min", "LPM"]);
    private static readonly IReadOnlyList<string> Milliliters = Array.AsReadOnly<string>(["ml", "ML", "cc"]);

    /// <summary>Returns the variants of <paramref name="unit"/>, in a fixed order; empty when it has none.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="unit"/> is null.</exception>
    public static IReadOnlyList<string> Of(string unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        return unit switch
        {
            "g/dL" => GramsPerDeciliter,
            "mg/dL" => MilligramsPerDeciliter,
            "mmol/L" => MillimolesPerLiter,
            "%" => Percent,
            "10*3/uL" => ThousandsPerMicroliter,
            "10*6/uL" => MillionsPerMicroliter,
            "fL" => Femtoliters,
            "pg" => Picograms,
            "s" => Seconds,
            "{INR}" => Inr,
            "U/L" => UnitsPerLiter,
            "[pH]" => Ph,
            "mm[Hg]" => MillimetersOfMercury,
            "/min" => PerMinute,
            "Cel" => Celsius,
            "{score}" => Score,
            "L/min" => LitersPerMinute,
            "mL" => Milliliters,
            _ => CaseVariants(unit),
        };
    }

    /// <summary>
    /// Whether <paramref name="text"/> is a variant spelling of <paramref name="unit"/>: one of its authored variants
    /// (<see cref="Of"/>), or the unit in another letter case. The unit itself is not a variant of itself.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="unit"/> is null.</exception>
    public static bool IsVariantOf(string text, string unit)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(unit);
        return !string.Equals(text, unit, StringComparison.Ordinal)
            && (string.Equals(text, unit, StringComparison.OrdinalIgnoreCase) || Of(unit).Contains(text, StringComparer.Ordinal));
    }

    private static IReadOnlyList<string> CaseVariants(string unit)
    {
        string upper = unit.ToUpperInvariant();

        // CA1308 guards normalization; here the lower case form is itself the variant written.
#pragma warning disable CA1308
        string lower = unit.ToLowerInvariant();
#pragma warning restore CA1308
        return Array.AsReadOnly<string>(
        [
            .. new[] { upper, lower }.Where(variant => !string.Equals(variant, unit, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal),
        ]);
    }
}
