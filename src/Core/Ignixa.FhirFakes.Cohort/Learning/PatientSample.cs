// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// The <c>capacity</c> patients of one measured item with the smallest keys, each with a summary of its values: its two
/// smallest distinct values and whether it has more. Patient keys are uniform hashes (<see cref="PatientKeys"/>), so
/// this is a bottom-k sample; it counts <c>min(capacity, distinct patients)</c> exactly and, after implausible values are
/// left out, gives a lower bound on the patients left with a plausible value. Not thread-safe.
/// </summary>
/// <remarks>
/// Order independent: the sample is the set of the smallest keys, a function of the patients alone, and a sampled
/// patient is never evicted (a key is evicted only when <c>capacity</c> smaller keys have been seen, which rules it out
/// of the final sample), so every sampled patient's summary covers all of its values. Memory: <c>capacity</c> entries.
/// </remarks>
internal sealed class PatientSample(int capacity)
{
    private readonly SortedSet<ulong> _keys = [];
    private readonly Dictionary<ulong, Summary> _patients = [];

    /// <summary>The distinct patients seen, at most the capacity.</summary>
    public int Count => _keys.Count;

    /// <summary>Records one value of <paramref name="patient"/>.</summary>
    public void Add(ulong patient, double value)
    {
        if (_patients.TryGetValue(patient, out Summary summary))
        {
            _patients[patient] = summary.With(value);
            return;
        }

        if (_keys.Count == capacity)
        {
            ulong largest = _keys.Max;
            if (patient > largest)
            {
                return;
            }

            _keys.Remove(largest);
            _patients.Remove(largest);
        }

        _keys.Add(patient);
        _patients.Add(patient, new Summary(value, double.NaN, 1));
    }

    /// <summary>
    /// The sampled patients certainly holding a value within <paramref name="bound"/> in magnitude: a lower bound on all
    /// such patients, from each patient's two smallest distinct values.
    /// </summary>
    public int CountWithMagnitudeWithin(double bound) =>
        _patients.Values.Count(summary => Math.Abs(summary.Smallest) <= bound || (summary.Distinct >= 2 && Math.Abs(summary.Second) <= bound));

    // A patient's two smallest distinct values (Second is NaN with one) and its distinct values, counted up to 3.
    private readonly record struct Summary(double Smallest, double Second, int Distinct)
    {
        public Summary With(double value)
        {
            if (value == Smallest || value == Second)
            {
                return this;
            }

            int distinct = Math.Min(Distinct + 1, 3);
            if (value < Smallest)
            {
                return new Summary(value, Smallest, distinct);
            }

            return Distinct == 1 || value < Second ? new Summary(Smallest, value, distinct) : this with { Distinct = distinct };
        }
    }
}
