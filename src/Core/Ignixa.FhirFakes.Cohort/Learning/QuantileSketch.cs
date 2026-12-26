// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// A bounded quantile sketch whose every result depends only on the multiset of values added (and, for
/// <see cref="WindowedKnots"/>, their patients), never on the order they were added in. Not thread-safe.
/// </summary>
/// <remarks>
/// <para><b>Buckets.</b> Each finite value maps to its order-preserving 64-bit key (the IEEE-754 bits with the sign
/// folded so keys sort like values); a bucket holds every value whose key shifted right by the sketch's current shift is
/// equal, so a bucket is a contiguous value range, and at shift 0 a bucket is one exact value. Each bucket keeps its count,
/// its smallest and largest value and a <see cref="PatientCounter"/> capped at <see cref="PatientsPerWindow"/>. When an
/// addition makes more than <c>capacity</c> buckets, the shift grows by one (merging neighbouring key pairs) until there
/// are at most <c>capacity</c>.</para>
/// <para><b>Order independence.</b> The number of buckets a multiset needs at a shift only grows as values are added
/// and only shrinks as the shift grows, so the final shift is the smallest one at which the whole multiset fits in
/// <c>capacity</c> buckets, whatever the order; the buckets at that shift, and their counts, extremes and capped patient
/// counts, are then functions of the multiset alone.</para>
/// <para><b>Error.</b> Values inside a bucket are taken to be spread evenly between its smallest and largest value, so
/// a quantile is exact while every bucket is a single value (fewer distinct values than <c>capacity</c>, typical for
/// values rounded to a few decimals) and is otherwise off by at most the width of the bucket it falls in. At shift
/// <c>s</c> a bucket of normal positive (or negative) values spans at most a relative width of <c>2^(s - 52)</c> of its
/// values' magnitude; the shift is the smallest that fits, so a sketch at capacity 2048 over values within a factor of
/// 2^k of each other uses about 2048 / k buckets per binade. The smallest and largest values are always exact.</para>
/// <para><b>Memory.</b> At most <c>capacity + 1</c> buckets, each about 100 bytes with its dictionary entry, plus, once
/// it holds a patient, a <see cref="PatientCounter"/> of up to <see cref="PatientsPerWindow"/> keys (8 bytes each).</para>
/// </remarks>
internal sealed class QuantileSketch
{
    /// <summary>The capacity learned sections use: exact for up to 2048 distinct values; beyond that a bucket spans, for
    /// example, at most 1/128 of its values' magnitude when the values span 13 binades.</summary>
    public const int DefaultCapacity = 2048;

    private const int MaxShift = 63;
    private const ulong SignBit = 0x8000_0000_0000_0000;

    private readonly int _capacity;
    private Dictionary<ulong, Bucket> _buckets = [];
    private int _shift;

    // Buckets in value order with the rank of each one's first value; rebuilt after an addition.
    private Bucket[]? _sorted;
    private long[]? _firstRanks;

    /// <summary>Creates a sketch of at most <paramref name="capacity"/> buckets (at least 2) that tracks no patients.</summary>
    public QuantileSketch(int capacity)
        : this(capacity, patientsPerWindow: 0)
    {
    }

    /// <summary>
    /// Creates a sketch of at most <paramref name="capacity"/> buckets (at least 2) whose <see cref="WindowedKnots"/>
    /// each rest on <paramref name="patientsPerWindow"/> distinct patients; 0 tracks no patients.
    /// </summary>
    public QuantileSketch(int capacity, int patientsPerWindow)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 2);
        ArgumentOutOfRangeException.ThrowIfNegative(patientsPerWindow);
        _capacity = capacity;
        PatientsPerWindow = patientsPerWindow;
    }

    private QuantileSketch(QuantileSketch source, Func<Bucket, bool> keep)
        : this(source._capacity, source.PatientsPerWindow)
    {
        _shift = source._shift;
        foreach ((ulong key, Bucket bucket) in source._buckets)
        {
            if (keep(bucket))
            {
                _buckets.Add(key, bucket.Copy());
                Count += bucket.Count;
            }
        }
    }

    /// <summary>The distinct patients each <see cref="WindowedKnots"/> window rests on; 0 when patients are not tracked.</summary>
    public int PatientsPerWindow { get; }

    /// <summary>The values added.</summary>
    public long Count { get; private set; }

    /// <summary>The buckets held, at most the capacity.</summary>
    public int BucketCount => _buckets.Count;

    /// <summary>The distinct patients of every value, capped at <see cref="PatientsPerWindow"/>: exact below it.</summary>
    public int DistinctPatients
    {
        get
        {
            if (PatientsPerWindow == 0)
            {
                return 0;
            }

            var patients = new PatientCounter(PatientsPerWindow);
            foreach (Bucket bucket in _buckets.Values)
            {
                bucket.CountPatientsInto(patients);
            }

            return patients.Count;
        }
    }

    /// <summary>
    /// The distinct patients with a value above <paramref name="least"/>, capped at <see cref="PatientsPerWindow"/>: exact
    /// below it while every bucket at <paramref name="least"/> is a single value, as counts are.
    /// </summary>
    public int DistinctPatientsAbove(double least)
    {
        var patients = new PatientCounter(PatientsPerWindow);
        foreach (Bucket bucket in _buckets.Values.Where(bucket => bucket.Max > least))
        {
            bucket.CountPatientsInto(patients);
        }

        return patients.Count;
    }

    /// <summary>Adds a finite value that belongs to no known patient.</summary>
    public void Add(double value) => Add(value, patient: null, count: 1);

    /// <summary>Adds a finite value of <paramref name="patient"/> (a <see cref="PatientKeys"/> key).</summary>
    public void Add(double value, ulong patient) => Add(value, patient, count: 1);

    /// <summary>Adds <paramref name="count"/> (at least 1) copies of a finite value of <paramref name="patient"/>, when known.</summary>
    public void Add(double value, ulong? patient, long count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Quantile values must be finite.");
        }

        // Adding +0.0 turns -0.0 into +0.0, so the two zeros share a bucket.
        value += 0.0;
        ulong key = OrderedKey(value) >> _shift;
        if (!_buckets.TryGetValue(key, out Bucket? bucket))
        {
            bucket = new Bucket(value, PatientsPerWindow);
            _buckets.Add(key, bucket);
        }

        bucket.Add(value, patient, count);
        Count += count;
        _sorted = null;
        while (_buckets.Count > _capacity)
        {
            Coarsen();
        }
    }

    /// <summary>
    /// Returns <paramref name="count"/> knots at the equally spaced probabilities 0 to 1: knot i is the value at the
    /// fractional rank <c>i / (count - 1) * (Count - 1)</c>, linearly interpolated between neighbouring ranks. The first
    /// and last knots are the smallest and largest values.
    /// </summary>
    /// <exception cref="InvalidOperationException">The sketch is empty.</exception>
    public IReadOnlyList<double> Knots(int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 2);
        ThrowIfEmpty();
        var knots = new double[count];
        for (int i = 0; i < count; i++)
        {
            knots[i] = Quantile((double)i / (count - 1));
        }

        return knots;
    }

    /// <summary>The value at probability <paramref name="p"/> in [0, 1], interpolated as <see cref="Knots"/> does.</summary>
    /// <exception cref="InvalidOperationException">The sketch is empty.</exception>
    public double Quantile(double p)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(p, 0.0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(p, 1.0);
        ThrowIfEmpty();
        double rank = p * (Count - 1);
        long low = (long)rank;
        double value = ValueAt(low);
        if (low + 1 >= Count || rank == low)
        {
            return value;
        }

        double next = ValueAt(low + 1);
        return Math.Min(value + ((next - value) * (rank - low)), next);
    }

    /// <summary>
    /// Returns <paramref name="count"/> knots at the equally spaced probabilities 0 to 1, each the mean of a window of
    /// whole buckets resting on at least <see cref="PatientsPerWindow"/> distinct patients, so no knot is one patient's
    /// values. Knot i's window starts at the bucket holding rank <c>i / (count - 1) * (Count - 1)</c> (rounded half away
    /// from zero) and grows one bucket at a time toward whichever side's next rank is nearer that rank (the lower side on
    /// a tie) until it rests on enough patients, or holds every value. When the bucket that completes a window rests on
    /// enough patients by itself, the window is that bucket alone: the patients of the others are too few, and a mean of
    /// theirs with one value many patients share would give theirs away. A bucket contributes its count times its midpoint,
    /// which is exact for a bucket of one value. Knots are made non-decreasing by carrying the largest knot so far
    /// forward, so a knot is always the mean of some window that rests on enough patients.
    /// </summary>
    /// <remarks>
    /// A window rests on enough patients but its mean can still be dominated by one of them: a patient with far more
    /// values than the others in the window weighs in proportion to their values.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The sketch is empty or tracks no patients.</exception>
    public double[] WindowedKnots(int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 2);
        ThrowIfEmpty();
        if (PatientsPerWindow == 0)
        {
            throw new InvalidOperationException("The sketch tracks no patients, so it has no patient-sized windows.");
        }

        (Bucket[] buckets, long[] firstRanks) = Sorted();
        var knots = new double[count];
        for (int i = 0; i < count; i++)
        {
            double rank = (double)i / (count - 1) * (Count - 1);
            int low = BucketOfRank((long)Math.Round(rank, MidpointRounding.AwayFromZero));
            int high = low;
            var patients = new PatientCounter(PatientsPerWindow);
            buckets[low].CountPatientsInto(patients);
            while (patients.Count < PatientsPerWindow && (low > 0 || high < buckets.Length - 1))
            {
                double below = low > 0 ? rank - (firstRanks[low] - 1) : double.PositiveInfinity;
                double above = high < buckets.Length - 1 ? firstRanks[high + 1] - rank : double.PositiveInfinity;
                int next = below <= above ? --low : ++high;
                buckets[next].CountPatientsInto(patients);
                if (buckets[next].PatientCount == PatientsPerWindow)
                {
                    low = high = next;
                }
            }

            // Summed in value order, so one multiset always gives the same bits.
            double sum = 0;
            long values = 0;
            for (int b = low; b <= high; b++)
            {
                sum += buckets[b].Count * buckets[b].Midpoint;
                values += buckets[b].Count;
            }

            knots[i] = i > 0 ? Math.Max(knots[i - 1], sum / values) : sum / values;
        }

        return knots;
    }

    /// <summary>
    /// A copy without the buckets whose values all lie beyond <paramref name="bound"/> in magnitude. A bucket spans at
    /// most one binade unless the values span over a thousand, so values more than a factor of two beyond the rest never
    /// share a bucket with them.
    /// </summary>
    public QuantileSketch WithinMagnitude(double bound) => new(this, bucket => !(bucket.Min > bound || bucket.Max < -bound));

    // The order-preserving key: positive values (sign clear) above negative ones, and negative ones inverted so a larger
    // magnitude sorts lower.
    private static ulong OrderedKey(double value)
    {
        ulong bits = (ulong)BitConverter.DoubleToInt64Bits(value);
        return (bits & SignBit) == 0 ? bits | SignBit : ~bits;
    }

    // Merges each pair of neighbouring keys. Buckets are visited in key order so the merge never depends on dictionary
    // enumeration order; at MaxShift every value falls in one of two buckets (negative, positive), within any capacity.
    private void Coarsen()
    {
        _shift++;
        Dictionary<ulong, Bucket> merged = [];
        foreach ((ulong key, Bucket bucket) in _buckets.OrderBy(entry => entry.Key))
        {
            ulong coarse = key >> 1;
            if (merged.TryGetValue(coarse, out Bucket? existing))
            {
                existing.Merge(bucket);
            }
            else
            {
                merged.Add(coarse, bucket);
            }
        }

        _buckets = merged;
        if (_shift == MaxShift && _buckets.Count > _capacity)
        {
            throw new InvalidOperationException("Unreachable: two buckets cover every finite value.");
        }
    }

    private (Bucket[] Buckets, long[] FirstRanks) Sorted()
    {
        if (_sorted is null || _firstRanks is null)
        {
            // Buckets are disjoint value ranges, so their smallest values order them.
            _sorted = [.. _buckets.Values.OrderBy(bucket => bucket.Min)];
            _firstRanks = new long[_sorted.Length];
            long rank = 0;
            for (int i = 0; i < _sorted.Length; i++)
            {
                _firstRanks[i] = rank;
                rank += _sorted[i].Count;
            }
        }

        return (_sorted, _firstRanks);
    }

    // The index in Sorted() of the bucket holding the 0-based rank.
    private int BucketOfRank(long rank)
    {
        (_, long[] firstRanks) = Sorted();
        int index = Array.BinarySearch(firstRanks, rank);
        return index >= 0 ? index : ~index - 1;
    }

    // The value of the 0-based rank, the bucket's values spread evenly from its smallest to its largest.
    private double ValueAt(long rank)
    {
        (Bucket[] buckets, long[] firstRanks) = Sorted();
        int index = BucketOfRank(rank);
        Bucket bucket = buckets[index];
        long offset = rank - firstRanks[index];
        return bucket.Count == 1 || bucket.Min == bucket.Max
            ? bucket.Min
            : Math.Min(bucket.Min + ((bucket.Max - bucket.Min) * ((double)offset / (bucket.Count - 1))), bucket.Max);
    }

    private void ThrowIfEmpty()
    {
        if (Count == 0)
        {
            throw new InvalidOperationException("An empty quantile sketch has no knots.");
        }
    }


    private sealed class Bucket(double first, int patientCap)
    {
        private PatientCounter? _patients;

        public long Count { get; private set; }

        public double Min { get; private set; } = first;

        public double Max { get; private set; } = first;

        // The mean of the bucket's values when spread evenly over [Min, Max]; exact for one value.
        public double Midpoint => Min == Max ? Min : (Min * 0.5) + (Max * 0.5);

        public int PatientCount => _patients?.Count ?? 0;

        public void Add(double value, ulong? patient, long count)
        {
            Count += count;
            Min = Math.Min(Min, value);
            Max = Math.Max(Max, value);
            if (patient is { } key && patientCap > 0)
            {
                (_patients ??= new PatientCounter(patientCap)).Add(key);
            }
        }

        public void Merge(Bucket other)
        {
            Count += other.Count;
            Min = Math.Min(Min, other.Min);
            Max = Math.Max(Max, other.Max);
            if (other._patients is { } patients)
            {
                (_patients ??= new PatientCounter(patientCap)).UnionWith(patients);
            }
        }

        public void CountPatientsInto(PatientCounter counter)
        {
            if (_patients is not null)
            {
                counter.UnionWith(_patients);
            }
        }

        public Bucket Copy()
        {
            var copy = new Bucket(Min, patientCap) { Count = Count, Max = Max };
            copy._patients = _patients?.Copy();
            return copy;
        }
    }
}
