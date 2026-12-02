// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
using System.Globalization;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Lays the keys' normalized weights over [0, 1) in ordinal key order, so the outcome never depends
/// on the order keys were written or enumerated.
/// </summary>
internal sealed class CategoricalDistribution : ICategoricalDistribution
{
    private readonly WeightedChoice<string> _choice;

    private CategoricalDistribution(WeightedChoice<string> choice)
    {
        _choice = choice;
    }

    public IReadOnlyList<string> Keys => _choice.Values;

    public string Pick(double u) => _choice.Pick(u);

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

        return new CategoricalDistribution(new WeightedChoice<string>([.. keys.Select((key, i) => (key, values[i]))]));
    }
}
