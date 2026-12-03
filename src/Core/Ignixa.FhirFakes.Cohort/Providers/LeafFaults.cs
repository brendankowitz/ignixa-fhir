// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// How the leaf faults change one field of a resource before it is emitted. Each helper injects (and so records) a fault
/// only when it changes the field, and where two faults compete for a field the first in precedence wins and the other
/// is not injected: a value is a sentinel, else implausible, else float noise; a unit is missing, else a variant; a code
/// is free text, else in the local system. A changed field always stays R4-valid.
/// </summary>
internal static class LeafFaults
{
    /// <summary>The run of underscores a redacted or unfilled text field holds.</summary>
    public const string Placeholder = "___";

    /// <summary>What trailing whitespace appends: one space.</summary>
    public const string TrailingSpace = " ";

    /// <summary>The placeholder number recorded instead of a measurement, written without decimals.</summary>
    public static readonly ScaledDecimal Sentinel = new(999_999, 0);

    /// <summary>The value of a measured result: <paramref name="value"/>, or a sentinel, implausible or noisy form of it.</summary>
    public static DecimalLiteral Value(in ResourceFaults faults, MeasuredItem item, ScaledDecimal value)
    {
        if (faults.Inject(FaultKind.SentinelValue))
        {
            return Sentinel;
        }

        if (item.ImplausibleValue is { } implausible && faults.Inject(FaultKind.ImplausibleValue))
        {
            return implausible;
        }

        return value.Units != 0 && faults.Inject(FaultKind.FloatNoise) ? DecimalLiteral.WithFloatNoise(value) : value;
    }

    /// <summary>
    /// The unit of a measured result's quantities: the item's unit text and UCUM code, a variant of the text with the code
    /// unchanged (a reader of the code is not misled, a reader of the text is), or neither.
    /// </summary>
    public static (string? Text, string? Code) Unit(in ResourceFaults faults, MeasuredItem item)
    {
        if (faults.Inject(FaultKind.MissingUnit))
        {
            return (null, null);
        }

        IReadOnlyList<string> variants = item.UnitVariants;
        return variants.Count > 0 && faults.Inject(FaultKind.UnitVariant)
            ? (variants[faults.Choose(FaultKind.UnitVariant, variants.Count)], item.UnitCode)
            : (item.Unit, item.UnitCode);
    }

    /// <summary>A display or text value, with trailing whitespace.</summary>
    public static string Text(in ResourceFaults faults, string text) =>
        faults.Inject(FaultKind.TrailingWhitespace) ? text + TrailingSpace : text;

    /// <summary>
    /// How a code is written: as free text when <paramref name="freeText"/> (the kind can carry the fault), else in the
    /// local code system, else as the standard coding.
    /// </summary>
    public static CodeForm Code(in ResourceFaults faults, bool freeText)
    {
        if (freeText && faults.Inject(FaultKind.FreeTextCode))
        {
            return CodeForm.TextOnly;
        }

        return faults.Inject(FaultKind.CodeSystemFallback) ? CodeForm.LocalSystem : CodeForm.Standard;
    }

    /// <summary>The precision of a clinical event time: a date alone, or the full dateTime.</summary>
    public static TimePrecision Time(in ResourceFaults faults) =>
        faults.Inject(FaultKind.ReducedDatePrecision) ? TimePrecision.Day : TimePrecision.Second;
}
