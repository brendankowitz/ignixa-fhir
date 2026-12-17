// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// An <see cref="ItemSpec"/> ready to sample: its value distribution is built once, values are rounded to
/// the item's decimals, and its draws use scopes named by its code (or by a catalog-qualified name, so two catalogs of
/// one provider charting the same code draw independently), so adding, removing or reordering other items never changes
/// this item's values. It also carries its <see cref="BaselineSpec"/> weights for <see cref="Engine.ValueProcess"/>.
/// </summary>
internal sealed class MeasuredItem
{
    private readonly IDistribution _values;
    private readonly byte _decimals;

    private MeasuredItem(string code, ItemSpec spec, IDistribution values, int index, string scopeName, BaselineSpec? baseline)
    {
        Code = code;
        Display = spec.Display;
        System = spec.System;
        Unit = spec.Unit;
        UnitCode = Ucum.IsCode(spec.Unit) ? spec.Unit : null;
        UnitVariants = DataQuality.UnitVariants.Of(spec.Unit);
        _values = values;
        _decimals = (byte)spec.Decimals;
        Index = index;
        Scope = PatientContext.NamedScope(scopeName);
        BaselineScope = PatientContext.NamedScope($"baseline:{scopeName}");
        LatentScope = PatientContext.NamedScope($"latent:{scopeName}");
        ReferenceLow = spec.ReferenceLow is { } low ? ScaledDecimal.Round(low, _decimals) : null;
        ReferenceHigh = spec.ReferenceHigh is { } high ? ScaledDecimal.Round(high, _decimals) : null;

        // Draws 0 and 1 reach the ends of a monotone distribution (quantiles, constants), bounding all its values; a mixture's
        // ends are its first and last components' ends, which the factor leaves far behind for any realistic catalog.
        ImplausibleValue = ScaledDecimal.TryRound(ImplausibleReading.Of(values.Sample(0), values.Sample(1)), _decimals, out ScaledDecimal implausible) ? implausible : null;

        double share = baseline?.BetweenPatientShare ?? 0;
        Lag1 = baseline?.Lag1 ?? 0;
        BetweenWeight = Math.Sqrt(share);
        WithinWeight = Math.Sqrt(1 - share);
        InnovationWeight = Math.Sqrt(1 - (Lag1 * Lag1));
    }

    public string Code { get; }

    public string Display { get; }

    /// <summary>The code system the item's catalog entry names, or null for the catalog's standard one.</summary>
    public string? System { get; }

    /// <summary>The unit as written in a quantity's <c>unit</c> text: the model's unit.</summary>
    public string Unit { get; }

    /// <summary>
    /// The UCUM code a quantity of this item carries with the UCUM <c>system</c>: <see cref="Unit"/> when it is a known valid
    /// UCUM code (<see cref="Ucum.Known"/>), else null and the quantity has its unit text alone.
    /// </summary>
    public string? UnitCode { get; }

    /// <summary>The spellings <see cref="FaultKind.UnitVariant"/> may write instead of <see cref="Unit"/>; see <see cref="DataQuality.UnitVariants"/>.</summary>
    public IReadOnlyList<string> UnitVariants { get; }

    /// <summary>
    /// The reading <see cref="FaultKind.ImplausibleValue"/> writes (<see cref="ImplausibleReading"/>) for the ends of the
    /// item's value distribution at draws 0 and 1. Null when it does not fit the item's decimals, which model validation
    /// allows only where the fault cannot be injected (its kind unrated or messiness off).
    /// </summary>
    public ScaledDecimal? ImplausibleValue { get; }

    /// <summary>The item's position in its provider's item table, which indexes per-item state such as baselines.</summary>
    public int Index { get; }

    /// <summary>The scope of this item's value draws within its provider, read by the <c>independent</c> tier.</summary>
    public ulong Scope { get; }

    /// <summary>The scope of the item's per-patient baseline draw, read by the <c>baseline</c> and <c>correlated</c> tiers.</summary>
    public ulong BaselineScope { get; }

    /// <summary>The scope of the item's per-measurement within-patient draws, read by the <c>baseline</c> and <c>correlated</c> tiers.</summary>
    public ulong LatentScope { get; }

    /// <summary>√s, the weight of the baseline in the item's normal score (<see cref="BaselineSpec.BetweenPatientShare"/>).</summary>
    public double BetweenWeight { get; }

    /// <summary>√(1 − s), the weight of the within-patient part in the item's normal score.</summary>
    public double WithinWeight { get; }

    /// <summary>φ, the AR(1) coefficient of the within-patient part within a stay (<see cref="BaselineSpec.Lag1"/>).</summary>
    public double Lag1 { get; }

    /// <summary>√(1 − φ²), the weight of a measurement's fresh draw in its AR(1) within-patient part.</summary>
    public double InnovationWeight { get; }

    /// <summary>The lower reference bound, rounded like values.</summary>
    public ScaledDecimal? ReferenceLow { get; }

    /// <summary>The upper reference bound, rounded like values.</summary>
    public ScaledDecimal? ReferenceHigh { get; }

    /// <summary>
    /// Builds the item at <paramref name="index"/> of its provider's item table from a validated model; <paramref name="path"/>
    /// locates it in error messages and <paramref name="baseline"/> is its <c>baselines</c> entry, if any. Its draws use
    /// scopes named by <paramref name="scopeName"/>, or by the code when null.
    /// </summary>
    public static MeasuredItem Create(string code, ItemSpec spec, string path, int index, BaselineSpec? baseline, string? scopeName = null) =>
        new(code, spec, DistributionFactory.Create(spec.Values, $"{path}.values"), index, scopeName ?? code, baseline);

    public ScaledDecimal Sample(double u) => ScaledDecimal.Round(_values.Sample(u), _decimals);

    /// <summary>
    /// Returns the v3-ObservationInterpretation code of <paramref name="value"/> against the reference range
    /// (<c>L</c>, <c>H</c> or <c>N</c>), or <see langword="null"/> when the item has no range. The value is compared with
    /// the written bounds exactly and at any scale (a sentinel has none). Callers pass the exact value a result is written
    /// from: with float noise, that is the value before the noise, so a noisy reading one binary step above a bound it
    /// equals is still flagged as at the bound, the way a laboratory system flags the value it stored.
    /// </summary>
    public string? Interpret(ScaledDecimal value)
    {
        if (ReferenceLow is null && ReferenceHigh is null)
        {
            return null;
        }

        if (ReferenceLow is { } low && value.CompareTo(low) < 0)
        {
            return "L";
        }

        return ReferenceHigh is { } high && value.CompareTo(high) > 0 ? "H" : "N";
    }
}
