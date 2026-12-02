// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// A medication mixed from several formulary drugs (for example an antibiotic with a beta-lactamase inhibitor,
/// or an intravenous fluid with added electrolytes). Its identity is its set of ingredients, so no two compounds
/// share one.
/// </summary>
public sealed record CompoundSpec
{
    private readonly IReadOnlyList<string> _ingredients = ModelCollections.EmptyList<string>();

    /// <summary>
    /// Display text of the compound: its Medication's narrative, its inline coding's display or text where the resource
    /// kind writes one, and the text-only <c>medicationCodeableConcept</c> when <see cref="Code"/> is null.
    /// </summary>
    public string Display { get; init; } = null!;

    /// <summary>Codes of <c>items.drug</c> entries, in listed order; at least two, no repeats.</summary>
    public IReadOnlyList<string> Ingredients { get => _ingredients; init => _ingredients = ModelCollections.List(value); }

    /// <summary>
    /// Relative share of medication orders, dispenses and administrations that choose this compound, alongside the
    /// drugs' weights; finite and at least 0, default 1.
    /// </summary>
    public double Weight { get; init; } = 1;

    /// <summary>
    /// The compound's own code (an RxNorm multiple-ingredient concept id by default), written where an order, dispense or
    /// administration codes its medication inline; <see langword="null"/> to write the display as text there instead. It
    /// is no <c>items.drug</c> code: those code single drugs.
    /// </summary>
    public string? Code { get; init; }

    /// <summary>
    /// The code system <see cref="Code"/> belongs to (an absolute URI, not the model's <c>canonicals.localCodeSystem</c>),
    /// or <see langword="null"/> (the default) for RxNorm; set only with a code.
    /// </summary>
    public string? System { get; init; }

    /// <summary>How the compound is given when picked, or <see langword="null"/> to write it without a dosage.</summary>
    public DosingSpec? Dosing { get; init; }

    /// <summary>
    /// The ingredient set as one string: the codes in ordinal order joined by <c>+</c>. Unambiguous because drug codes
    /// are digits, and independent of listed order, so it identifies the compound.
    /// </summary>
    internal string IngredientSetKey => SetKey(Ingredients);

    /// <summary>The <see cref="IngredientSetKey"/> of a compound with <paramref name="ingredients"/>.</summary>
    internal static string SetKey(IEnumerable<string> ingredients) => string.Join('+', ingredients.Order(StringComparer.Ordinal));
}
