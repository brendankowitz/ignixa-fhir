// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Messiness;

/// <summary>
/// The spellings <see cref="FaultKind.UnitVariant"/> writes in place of a UCUM unit: authored case and spelling variants
/// for the units of the acute-care catalogs (as entered by hand or exported by other systems), and for any other unit its
/// all-upper and all-lower case forms. Every variant is non-empty and differs from its unit; a unit with no variant (one
/// without letters that is not authored) cannot carry the fault.
/// </summary>
internal static class UnitVariants
{
    private static readonly string[] GramsPerDeciliter = ["G/DL", "g/dl", "gm/dL"];
    private static readonly string[] MilligramsPerDeciliter = ["MG/DL", "mg/dl"];
    private static readonly string[] MillimolesPerLiter = ["MMOL/L", "mmol/l"];
    private static readonly string[] Percent = ["percent", "pct"];
    private static readonly string[] ThousandsPerMicroliter = ["K/uL", "10^3/uL", "x10E3/uL"];
    private static readonly string[] MillionsPerMicroliter = ["M/uL", "10^6/uL", "x10E6/uL"];
    private static readonly string[] Femtoliters = ["fl", "FL"];
    private static readonly string[] Picograms = ["PG"];
    private static readonly string[] Seconds = ["sec", "seconds"];
    private static readonly string[] Inr = ["INR", "ratio"];
    private static readonly string[] UnitsPerLiter = ["IU/L", "u/L", "units/L"];
    private static readonly string[] Ph = ["pH", "units"];
    private static readonly string[] MillimetersOfMercury = ["mmHg", "mm Hg"];
    private static readonly string[] PerMinute = ["bpm", "per min", "/MIN"];
    private static readonly string[] Celsius = ["C", "degC", "deg C"];
    private static readonly string[] Score = ["score", "points"];
    private static readonly string[] LitersPerMinute = ["l/min", "LPM"];
    private static readonly string[] Milliliters = ["ml", "ML", "cc"];

    /// <summary>Returns the variants of <paramref name="unit"/>, in a fixed order; empty when it has none.</summary>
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
    public static bool IsVariantOf(string text, string unit)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(unit);
        return !string.Equals(text, unit, StringComparison.Ordinal)
            && (string.Equals(text, unit, StringComparison.OrdinalIgnoreCase) || Of(unit).Contains(text, StringComparer.Ordinal));
    }

    private static string[] CaseVariants(string unit)
    {
        string upper = unit.ToUpperInvariant();

        // CA1308 guards normalization; here the lower case form is itself the variant written.
#pragma warning disable CA1308
        string lower = unit.ToLowerInvariant();
#pragma warning restore CA1308
        return
        [
            .. new[] { upper, lower }.Where(variant => !string.Equals(variant, unit, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal),
        ];
    }
}
