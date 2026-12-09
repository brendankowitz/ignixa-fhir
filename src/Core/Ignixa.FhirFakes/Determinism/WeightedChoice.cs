// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;

namespace Ignixa.FhirFakes.Determinism;

/// <summary>
/// Picks one value from a weighted table with a single uniform draw: the normalized weights are laid over [0, 1) in the
/// order given, so the outcome depends only on the draw and the table. Immutable, so thread-safe. Values are frozen.
/// </summary>
/// <typeparam name="T">The value type.</typeparam>
public sealed class WeightedChoice<T>
    where T : notnull
{
    private readonly T[] _values;

    // Cumulative normalized weights. From the last positively weighted entry onward the bound is exactly 1, so rounding
    // can never hand a draw to a trailing zero-weight entry.
    private readonly double[] _upper;

    // Index of the last positively weighted entry: every draw, including u = 1, resolves at or before it.
    private readonly int _lastPositive;

    /// <param name="entries">The values and their weights: finite, non-negative and summing to a positive value.</param>
    /// <exception cref="ArgumentException">A weight is negative or not finite, or the weights do not sum to a positive value.</exception>
    public WeightedChoice(IReadOnlyList<(T Value, double Weight)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        _values = new T[entries.Count];
        _upper = new double[entries.Count];

        // Each weight is read once, so a list that changes under the constructor cannot pass validation with one value
        // and lay out the table with another.
        double[] weights = new double[entries.Count];
        double total = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            (T value, double weight) = entries[i];
            ArgumentNullException.ThrowIfNull(value, nameof(entries));
            if (!double.IsFinite(weight) || weight < 0)
            {
                throw new ArgumentException($"Weight {i} must be finite and at least 0.", nameof(entries));
            }

            _values[i] = value;
            weights[i] = weight;
            total += weight;
        }

        if (!double.IsFinite(total) || total <= 0)
        {
            throw new ArgumentException("Weights must sum to a finite number greater than 0.", nameof(entries));
        }

        _lastPositive = -1;
        for (int i = 0; i < weights.Length; i++)
        {
            if (weights[i] > 0)
            {
                _lastPositive = i;
            }
        }

        double cumulative = 0;
        for (int i = 0; i < weights.Length; i++)
        {
            cumulative += weights[i];
            _upper[i] = i >= _lastPositive ? 1.0 : cumulative / total;
        }

        Values = Array.AsReadOnly(_values);
    }

    /// <summary>The values in table order.</summary>
    public IReadOnlyList<T> Values { get; }

    /// <summary>The value the uniform draw <paramref name="u"/> in [0, 1] picks.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="u"/> is not in [0, 1] (NaN included).</exception>
    public T Pick(double u) => _values[PickIndex(u, out _, out _)];

    /// <summary>
    /// The index of the entry the uniform draw <paramref name="u"/> in [0, 1] picks (the entry <see cref="Pick"/> returns),
    /// with the interval of [0, 1] that entry owns: <paramref name="u"/> lies in [<paramref name="lower"/>,
    /// <paramref name="upper"/>), except that <c>u = 1</c> picks the last positively weighted entry, whose upper bound is 1.
    /// Callers that sample within the chosen entry rescale the draw by these bounds.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="u"/> is not in [0, 1] (NaN included).</exception>
    public int PickIndex(double u, out double lower, out double upper)
    {
        if (!(u >= 0 && u <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(u), u, "A draw must lie in [0, 1].");
        }

        // First index whose upper bound exceeds u; zero-weight entries share their predecessor's bound and are skipped.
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

        lower = low == 0 ? 0.0 : _upper[low - 1];
        upper = _upper[low];
        return low;
    }

    /// <summary>
    /// Picks a value with probability <paramref name="share"/>. One draw both decides and picks: below the share,
    /// <c>u / share</c> is itself uniform on [0, 1).
    /// </summary>
    /// <remarks>
    /// The test is strict, so <c>u = 1</c> is never below a share and returns false even at share 1. That costs nothing
    /// in practice: draws come from <see cref="KeyedRandom.Uniform"/>, which lies in [0, 1).
    /// </remarks>
    /// <returns><see langword="true"/> when <paramref name="u"/> falls below <paramref name="share"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="u"/> or <paramref name="share"/> is not in [0, 1] (NaN included).
    /// </exception>
    public bool TryPickPresent(double u, double share, [MaybeNullWhen(false)] out T value)
    {
        if (!(share >= 0 && share <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(share), share, "A share must lie in [0, 1].");
        }

        if (!(u >= 0 && u <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(u), u, "A draw must lie in [0, 1].");
        }

        if (u < share)
        {
            value = Pick(u / share);
            return true;
        }

        value = default;
        return false;
    }
}
