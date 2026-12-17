// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// A validated coded catalog (<c>items.diagnosis</c>, <c>items.procedure</c>, …) ready to pick from. Codes are held in
/// ordinal order, so picks never depend on the order the model wrote them; zero-weight codes are never picked.
/// </summary>
internal sealed class CodedCatalog
{
    private readonly string[] _codes;
    private readonly string[] _displays;
    private readonly string?[] _systems;
    private readonly CodedValue?[] _categories;
    private readonly CodedValue?[] _bodySites;
    private readonly double[] _weights;
    private readonly Dictionary<string, int> _indexByCode;
    private readonly ICategoricalDistribution _picker;

    private CodedCatalog(
        string[] codes, string[] displays, string?[] systems, CodedValue?[] categories, CodedValue?[] bodySites, double[] weights, ICategoricalDistribution picker)
    {
        _codes = codes;
        _displays = displays;
        _systems = systems;
        _categories = categories;
        _bodySites = bodySites;
        _weights = weights;
        _picker = picker;
        _indexByCode = new Dictionary<string, int>(codes.Length, StringComparer.Ordinal);
        for (int i = 0; i < codes.Length; i++)
        {
            _indexByCode.Add(codes[i], i);
        }

        PositiveCount = weights.Count(weight => weight > 0);
    }

    /// <summary>The number of codes, including zero-weight ones; the size of a <see cref="PickDistinct"/> mask.</summary>
    public int Count => _codes.Length;

    /// <summary>The number of codes with a weight above 0: the most distinct codes one encounter can have.</summary>
    public int PositiveCount { get; }

    /// <summary>Builds the catalog at <paramref name="path"/> of a validated model, which has a code with a weight above 0.</summary>
    /// <exception cref="ModelValidationException">No code has a weight above 0.</exception>
    public static CodedCatalog Create(IReadOnlyDictionary<string, CodedItemSpec> catalog, string path)
    {
        string[] codes = [.. catalog.Keys.Order(StringComparer.Ordinal)];
        string[] displays = [.. codes.Select(code => catalog[code].Display)];
        string?[] systems = [.. codes.Select(code => catalog[code].System)];
        CodedValue?[] categories = [.. codes.Select(code => Coding(catalog[code].Category, catalog[code].CategoryDisplay))];
        CodedValue?[] bodySites = [.. codes.Select(code => Coding(catalog[code].BodySite, catalog[code].BodySiteDisplay))];
        double[] weights = [.. codes.Select(code => catalog[code].Weight)];
        Dictionary<string, double> byCode = codes.ToDictionary(code => code, code => catalog[code].Weight, StringComparer.Ordinal);
        ICategoricalDistribution picker = DistributionFactory.CreateCategorical(
            new DistributionSpec(DistributionFactory.CategoricalFamily, Value: null, Knots: null, byCode, Components: null), path);
        return new CodedCatalog(codes, displays, systems, categories, bodySites, weights, picker);

        // Validation sets a code and its display together.
        static CodedValue? Coding(string? code, string? display) => code is null ? null : new CodedValue(code, display!);
    }

    public string Code(int index) => _codes[index];

    public string Display(int index) => _displays[index];

    /// <summary>The code system the entry names, or null for the catalog's standard one.</summary>
    public string? System(int index) => _systems[index];

    /// <summary>The entry's SNOMED CT procedure category, or null for none.</summary>
    public CodedValue? Category(int index) => _categories[index];

    /// <summary>The entry's SNOMED CT body site, or null for none.</summary>
    public CodedValue? BodySite(int index) => _bodySites[index];

    /// <summary>The index of <paramref name="code"/>, or -1 when the catalog lacks it.</summary>
    public int IndexOf(string code) => _indexByCode.TryGetValue(code, out int index) ? index : -1;

    /// <summary>Picks a code for draw <paramref name="u"/> with probability proportional to its weight.</summary>
    public int Pick(double u) => _indexByCode[_picker.Pick(u)];

    /// <summary>
    /// Picks a code not yet in <paramref name="taken"/> for draw <paramref name="u"/>, with probability proportional to
    /// its weight among the codes still available, and marks it taken. The cumulative weights run in ordinal code
    /// order, so the pick depends only on <paramref name="u"/> and the codes already taken.
    /// </summary>
    /// <param name="u">A uniform draw in [0, 1).</param>
    /// <param name="taken">One flag per code (<see cref="Count"/>); at least one positively weighted code must be clear.</param>
    public int PickDistinct(double u, Span<bool> taken)
    {
        double total = 0;
        int last = -1;
        for (int i = 0; i < _weights.Length; i++)
        {
            if (!taken[i] && _weights[i] > 0)
            {
                total += _weights[i];
                last = i;
            }
        }

        // Rounding can put u * total at or above the last cumulative bound, so the last available code catches it.
        double target = u * total;
        double cumulative = 0;
        int picked = last;
        for (int i = 0; i < last; i++)
        {
            if (!taken[i] && _weights[i] > 0)
            {
                cumulative += _weights[i];
                if (target < cumulative)
                {
                    picked = i;
                    break;
                }
            }
        }

        taken[picked] = true;
        return picked;
    }
}
