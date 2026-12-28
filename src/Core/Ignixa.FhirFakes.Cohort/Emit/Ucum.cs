// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Collections.Frozen;
using Ignixa.FhirFakes.Terminology;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// UCUM, the code system of a quantity's <c>system</c> and <c>code</c>. A quantity carries them only when its unit is in
/// <see cref="Known"/>, a closed set of codes checked against the UCUM tables; any other unit is written as <c>unit</c> text
/// alone, since a well-formed but unknown atom (such as <c>mmHg</c> or <c>bpm</c>) under the UCUM system would be a
/// terminology error.
/// </summary>
internal static class Ucum
{
    /// <summary>The UCUM code system canonical.</summary>
    public const string System = CodeSystems.Ucum;

    /// <summary>
    /// The valid UCUM codes the engine writes with <see cref="System"/> (case-sensitive): the units of the acute-care
    /// catalogs, of the formulary's doses and rates and of minimum inhibitory concentrations, each verified against the
    /// UCUM specification. Adding a unit to a model's catalog without adding it here writes its quantities without a code;
    /// a dose or rate needs one of these.
    /// </summary>
    public static FrozenSet<string> Known { get; } = FrozenSet.Create(
        StringComparer.Ordinal,
        "%",
        "/min",
        "10*3/uL",
        "10*6/uL",
        "Cel",
        "L/min",
        "U/L",
        "[iU]",
        "[iU]/h",
        "[pH]",
        "fL",
        "g",
        "g/dL",
        "g/h",
        "meq",
        "mg",
        "mg/dL",
        "mg/h",
        "mL",
        "mL/h",
        "mm[Hg]",
        "mmol/L",
        "pg",
        "s",
        "ug",
        "ug/mL",
        "ug/min",
        "{INR}",
        "{score}");

    /// <summary>
    /// The seconds <paramref name="dose"/> <paramref name="unit"/> takes at <paramref name="rate"/> <paramref name="rateUnit"/>,
    /// or null when the rate is not an amount of the same kind of quantity (mass, volume or the same unit) per hour or minute.
    /// </summary>
    public static double? InfusionSeconds(double dose, string unit, double rate, string rateUnit)
    {
        int per = rateUnit.LastIndexOf('/');
        double? period = per < 0 ? null : rateUnit[(per + 1)..] switch
        {
            "h" => 3600,
            "min" => 60,
            _ => null,
        };
        if (period is not { } seconds)
        {
            return null;
        }

        (string doseKind, double doseSize) = Amount(unit);
        (string rateKind, double rateSize) = Amount(rateUnit[..per]);
        return doseKind == rateKind ? dose * doseSize / (rate * rateSize) * seconds : null;
    }

    /// <summary>Whether <paramref name="unit"/> is a known valid UCUM code; see <see cref="Known"/>.</summary>
    public static bool IsCode(string unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        return Known.Contains(unit);
    }

    // The kind of quantity a unit measures, and its size in that kind's smallest unit; an unlisted unit is a kind of its own.
    private static (string Kind, double Size) Amount(string unit) => unit switch
    {
        "g" => ("mass", 1_000_000),
        "mg" => ("mass", 1_000),
        "ug" => ("mass", 1),
        "L" => ("volume", 1_000),
        "mL" => ("volume", 1),
        _ => (unit, 1),
    };
}
