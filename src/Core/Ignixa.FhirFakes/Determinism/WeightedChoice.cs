// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;

namespace Ignixa.FhirFakes.Determinism;

/// <summary>
/// Picks one value from a weighted table with a single uniform draw: the normalized weights are laid over [0, 1) in the
/// order given, so the outcome depends only on the draw and the table. Values are frozen.
/// </summary>
/// <remarks>
/// The table is structurally immutable (its entries, their order and weights are fixed at construction), so it is safe to
/// share across threads; the values themselves are not deep-frozen, and a mutable value stays as mutable as it was.
/// </remarks>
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

    /// <summary>Lays the normalized weights of <paramref name="entries"/> over [0, 1) in the order given.</summary>
    /// <param name="entries">
    /// The values and their weights: values non-null, weights finite and non-negative, summing to a finite positive value.
    /// Read once, at construction.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="entries"/> or one of its values is null.</exception>
    /// <exception cref="ArgumentException">
    /// A weight is negative or not finite, or the weights sum to a value that is not finite or not positive.
    /// </exception>
    public WeightedChoice(IReadOnlyList<(T Value, double Weight)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        // The count and each weight are read once, so a list that changes under the constructor cannot pass validation
        // with one shape and lay out the table with another.
        int count = entries.Count;
        _values = new T[count];
        _upper = new double[count];
        double[] weights = new double[count];
        double total = 0;
        _lastPositive = -1;
        for (int i = 0; i < count; i++)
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
            if (weight > 0)
            {
                _lastPositive = i;
            }
        }

        if (!double.IsFinite(total) || total <= 0)
        {
            throw new ArgumentException("Weights must sum to a finite number greater than 0.", nameof(entries));
        }

        double cumulative = 0;
        for (int i = 0; i < count; i++)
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
    /// <remarks>
    /// Normalization is floating-point, so a positive weight tiny beside the total can own an interval of zero width
    /// (<paramref name="lower"/> equal to <paramref name="upper"/>). Such an entry is never picked, except by <c>u = 1</c>
    /// when it is the last positively weighted entry, and callers that rescale must not divide by the width.
    /// </remarks>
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
