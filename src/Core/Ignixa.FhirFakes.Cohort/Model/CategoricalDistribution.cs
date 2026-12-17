// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
using System.Collections.ObjectModel;
using System.Globalization;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Lays the keys' normalized weights over [0, 1) in ordinal key order, so the outcome never depends
/// on the order keys were written or enumerated.
/// </summary>
internal sealed class CategoricalDistribution : ICategoricalDistribution
{

    private readonly string[] _keys;

    // Cumulative normalized weights per key. From the last positively weighted key onward the bound is
    // exactly 1, so rounding can never hand a draw to a trailing zero-weight key.
    private readonly double[] _upper;

    // Index of the last positively weighted key: every draw, including u = 1, resolves at or before it.
    private readonly int _lastPositive;

    private CategoricalDistribution(string[] keys, double[] upper, int lastPositive)
    {
        _keys = keys;
        _upper = upper;
        _lastPositive = lastPositive;
        Keys = new ReadOnlyCollection<string>(keys);
    }

    public IReadOnlyList<string> Keys { get; }

    public string Pick(double u)
    {
        // First index whose upper bound exceeds u; zero-weight keys share their predecessor's bound and are skipped.
        int low = 0;
        int high = _lastPositive;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (u < _upper[middle])
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return _keys[low];
    }

    /// <summary>
    /// Validates <c>categorical</c> weights at <paramref name="path"/>, adding every error found to <paramref name="errors"/>.
    /// </summary>
    /// <returns>The distribution, or <see langword="null"/> when errors were added.</returns>
    public static CategoricalDistribution? TryCreate(IReadOnlyDictionary<string, double>? weights, string path, List<ModelError> errors)
    {
        string weightsPath = $"{path}.weights";
        if (weights is null || weights.Count == 0)
        {
            errors.Add(new ModelError(weightsPath, "A categorical distribution requires at least one weighted key."));
            return null;
        }

        string[] keys = [.. weights.Keys];
        Array.Sort(keys, StringComparer.Ordinal);
        var values = new double[keys.Length];
        int errorCount = errors.Count;
        double total = 0;
        for (int i = 0; i < keys.Length; i++)
        {
            values[i] = weights[keys[i]];
            if (!double.IsFinite(values[i]) || values[i] < 0)
            {
                errors.Add(new ModelError(ModelPath.Property(weightsPath, keys[i]), string.Create(CultureInfo.InvariantCulture, $"Weights must be finite and at least 0 but is {values[i]}.")));
            }

            total += values[i];
        }

        if (errors.Count > errorCount)
        {
            return null;
        }

        if (!double.IsFinite(total) || total <= 0)
        {
            errors.Add(new ModelError(weightsPath, string.Create(CultureInfo.InvariantCulture, $"Weights must sum to a finite number greater than 0 but sum to {total}.")));
            return null;
        }

        int lastPositive = Array.FindLastIndex(values, value => value > 0);
        var upper = new double[keys.Length];
        double cumulative = 0;
        for (int i = 0; i < keys.Length; i++)
        {
            cumulative += values[i];
            upper[i] = i >= lastPositive ? 1.0 : cumulative / total;
        }

        return new CategoricalDistribution(keys, upper, lastPositive);
    }

}
