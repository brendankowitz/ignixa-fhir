// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Determinism;
using Ignixa.FhirFakes.Terminology;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// An authored, closed vocabulary a provider draws from: codes of one code system with their displays and weights,
/// picked by a uniform draw like a model's categorical distribution (weights laid out over [0, 1) in ordinal code order).
/// Immutable after construction, so thread-safe.
/// </summary>
internal sealed class WeightedCodes
{
    private readonly WeightedChoice<CodedValue> _choice;

    /// <param name="entries">
    /// The codes, their displays and their non-negative weights, which must sum to a positive value; codes must be distinct.
    /// </param>
    public WeightedCodes(IEnumerable<(string Code, string Display, double Weight)> entries)
    {
        var sorted = entries.OrderBy(entry => entry.Code, StringComparer.Ordinal).ToList();
        if (sorted.Select(entry => entry.Code).Distinct(StringComparer.Ordinal).Count() != sorted.Count)
        {
            throw new ArgumentException("Codes must be distinct.", nameof(entries));
        }

        _choice = new WeightedChoice<CodedValue>([.. sorted.Select(entry => (new CodedValue(entry.Code, entry.Display), entry.Weight))]);
    }

    /// <summary>
    /// A vocabulary of the weighted codes <paramref name="weights"/>, keeping their codes and displays; every code must be
    /// of <paramref name="system"/>, which the provider writes alongside them.
    /// </summary>
    /// <param name="table">The table's name, for errors.</param>
    /// <param name="system">The code system the provider writes for every code of the table.</param>
    /// <param name="weights">The weighted codes.</param>
    /// <exception cref="ArgumentException">A code is not of <paramref name="system"/>.</exception>
    public static WeightedCodes Of(string table, string system, IEnumerable<WeightedCode> weights) =>
        new(weights.Select(weight => weight.Code.System == system
            ? (weight.Code.Code, weight.Code.Display, weight.Weight)
            : throw new ArgumentException(
                $"Table '{table}' writes codes of {system}, but its code '{weight.Code.Code}' is of {weight.Code.System}.",
                nameof(weights))));

    /// <summary>The coding <paramref name="u"/> (uniform on [0, 1)) picks.</summary>
    public CodedValue Pick(double u) => _choice.Pick(u);

    /// <summary>
    /// A coding with probability <paramref name="share"/>, else null. One draw both decides and picks: below the share,
    /// <c>u / share</c> is itself uniform on [0, 1).
    /// </summary>
    public CodedValue? PickPresent(double u, double share) => _choice.TryPickPresent(u, share, out CodedValue value) ? value : null;
}
