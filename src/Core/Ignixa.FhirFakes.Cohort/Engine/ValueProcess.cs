// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// Draws the values of one stay's measurements under a <see cref="FidelityTier"/>, keeping every item's marginal
/// distribution in every tier. One instance per (patient, stay, item table); it holds the patient's baselines and the
/// stay's AR(1) state, so it is never shared between stays, patients or threads.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="FidelityTier.Independent"/>: an item's value is its distribution sampled at the uniform of its value scope
/// (<see cref="MeasuredItem.Scope"/>) and the measurement's slot.
/// </para>
/// <para>
/// <see cref="FidelityTier.Baseline"/> and <see cref="FidelityTier.Correlated"/>: the value is the distribution sampled at
/// Φ(z) with normal score <c>z = √s·b + √(1 − s)·e</c> (<see cref="BaselineSpec"/>). The baseline <c>b</c> is Φ⁻¹ of the
/// uniform at the item's baseline scope and slot 0, so one per patient whatever the stay; <c>e</c> is Φ⁻¹ of the uniform at
/// the item's latent scope and the measurement's slot. Under <see cref="FidelityTier.Correlated"/> the baselines of an
/// item's baseline group and the <c>e</c> of one measured group are mixed by the group's <see cref="CorrelationFactor"/>,
/// and <c>e</c> is chained per item over the stay's measurements in time order (effective instant, then draw index): the
/// first is its draw <c>η</c>, each later one <c>φ·e₋₁ + √(1 − φ²)·η</c>. With equal φ and s, items of a group correlate
/// exactly as configured; otherwise more weakly.
/// </para>
/// <para>
/// Blood pressures of one group are coherent in every tier (<see cref="BloodPressureGroup"/>): the normal scores they draw,
/// their baselines' included, are correlated before anything else, and their values are ordered after sampling.
/// </para>
/// <para>
/// A value is a pure function of its own draws (and those of the blood pressures charted with it) in <see cref="FidelityTier.Independent"/> and
/// <see cref="FidelityTier.Baseline"/>, so dropping trailing measurements keeps every remaining value. Under
/// <see cref="FidelityTier.Correlated"/> it also depends on the measurements before it in time, which the stay's whole set
/// of draws determines: values are deterministic given that set, but a different count (another density) changes them.
/// </para>
/// <para>
/// Uniforms are clamped to [2⁻⁵³, 1 − 2⁻⁵³] before Φ⁻¹, which rejects 0, and Φ(z) to the same range before sampling,
/// because Φ saturates to exactly 0 or 1 in the far tails.
/// </para>
/// </remarks>
internal sealed class ValueProcess
{
    private const double MinProbability = 1.0 / 9007199254740992.0;
    private const double MaxProbability = 1.0 - MinProbability;
    private const ulong BaselineSlot = 0;

    private readonly FidelityTier _tier;
    private readonly PatientContext _patient;
    private readonly int _providerId;
    private readonly int _stayOrdinal;
    private readonly IReadOnlyList<ItemGroup> _baselineGroups;
    private readonly ScaledDecimal[] _values;
    private readonly double[] _scores;
    private readonly double[] _baselineScores;

    // Per item index; NaN until drawn (baselines) or until the item's first measurement in the stay (AR state).
    private readonly double[] _baselines;
    private readonly double[] _previous;

    // Set by Prepare under the correlated tier: every draw's values, draw d's at [_offsets[d], _offsets[d + 1]).
    private ScaledDecimal[]? _prepared;
    private int[] _offsets = [];

    /// <param name="tier">The provider's tier.</param>
    /// <param name="patient">The patient being generated.</param>
    /// <param name="providerId">The provider whose draws these are.</param>
    /// <param name="stayOrdinal">The stay; draw <c>d</c> uses slot <see cref="PatientContext.Slot"/>(stay, d).</param>
    /// <param name="baselineGroups">
    /// Per item index of the provider's item table, the group whose correlation mixes the item's baseline; every member's
    /// <see cref="MeasuredItem.Index"/> must map back to that same group.
    /// </param>
    /// <param name="maxGroupSize">The size of the largest measured group or group in <paramref name="baselineGroups"/>.</param>
    public ValueProcess(FidelityTier tier, PatientContext patient, int providerId, int stayOrdinal, IReadOnlyList<ItemGroup> baselineGroups, int maxGroupSize)
    {
        _tier = tier;
        _patient = patient;
        _providerId = providerId;
        _stayOrdinal = stayOrdinal;
        _baselineGroups = baselineGroups;
        _values = new ScaledDecimal[maxGroupSize];
        if (tier == FidelityTier.Independent)
        {
            _scores = new double[maxGroupSize];
            _baselineScores = [];
            _baselines = [];
            _previous = [];
            return;
        }

        _scores = new double[maxGroupSize];
        _baselineScores = new double[maxGroupSize];
        _baselines = new double[baselineGroups.Count];
        _previous = new double[baselineGroups.Count];
        _baselines.AsSpan().Fill(double.NaN);
        _previous.AsSpan().Fill(double.NaN);
    }

    /// <summary>Parses a tier name that validation accepted.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="name"/> is not a tier.</exception>
    public static FidelityTier ParseTier(string name) => name switch
    {
        FidelitySection.Independent => FidelityTier.Independent,
        FidelitySection.Baseline => FidelityTier.Baseline,
        FidelitySection.Correlated => FidelityTier.Correlated,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not a fidelity tier."),
    };

    /// <summary>
    /// Under the correlated tier, draws every value of the stay, running each item's AR(1) chain in time order over draws
    /// at <paramref name="times"/> measuring <paramref name="groups"/> (both indexed by draw); does nothing otherwise, where
    /// order does not matter. Call once, before <see cref="Values"/>.
    /// </summary>
    public void Prepare(long[] times, ItemGroup[] groups) => Prepare(times, groups, shared: null);

    /// <summary>As <see cref="Prepare(long[], ItemGroup[])"/> for a stay whose every draw measures <paramref name="group"/>.</summary>
    public void Prepare(long[] times, ItemGroup group) => Prepare(times, groups: [], group);

    /// <summary>
    /// Returns the values of <paramref name="group"/>'s items, in its order, for draw <paramref name="draw"/>, which measures
    /// that group. The span is valid until the next call.
    /// </summary>
    public ReadOnlySpan<ScaledDecimal> Values(int draw, ItemGroup group) => _prepared is { } prepared
        ? prepared.AsSpan(_offsets[draw], _offsets[draw + 1] - _offsets[draw])
        : Sample(group, PatientContext.Slot(_stayOrdinal, draw));

    private void Prepare(long[] times, ItemGroup[] groups, ItemGroup? shared)
    {
        if (_tier != FidelityTier.Correlated)
        {
            return;
        }

        int count = times.Length;
        _offsets = new int[count + 1];
        for (int draw = 0; draw < count; draw++)
        {
            _offsets[draw + 1] = _offsets[draw] + (shared ?? groups[draw]).Items.Length;
        }

        _prepared = new ScaledDecimal[_offsets[count]];

        // OrderBy is stable, so draws at one instant keep draw-index order.
        foreach (int draw in Enumerable.Range(0, count).OrderBy(draw => times[draw]))
        {
            Sample(shared ?? groups[draw], PatientContext.Slot(_stayOrdinal, draw)).CopyTo(_prepared.AsSpan(_offsets[draw]));
        }
    }

    private ReadOnlySpan<ScaledDecimal> Sample(ItemGroup group, ulong slot)
    {
        ReadOnlySpan<MeasuredItem> items = group.Items;
        Span<ScaledDecimal> values = _values.AsSpan(0, items.Length);
        if (_tier == FidelityTier.Independent)
        {
            for (int k = 0; k < items.Length; k++)
            {
                values[k] = items[k].Sample(_patient.Uniform(_providerId, items[k].Scope, slot));
            }

            if (group.BloodPressure is { } pressures)
            {
                SampleTogether(pressures, items, slot, values);
            }

            return values;
        }

        bool correlated = _tier == FidelityTier.Correlated;
        Span<double> within = _scores.AsSpan(0, items.Length);
        for (int k = 0; k < items.Length; k++)
        {
            within[k] = Score(_patient.Uniform(_providerId, items[k].LatentScope, slot));
        }

        if (correlated)
        {
            group.Correlation?.Mix(within);
        }

        group.BloodPressure?.Mix(within);

        for (int k = 0; k < items.Length; k++)
        {
            MeasuredItem item = items[k];
            double e = within[k];
            if (correlated)
            {
                double previous = _previous[item.Index];
                if (!double.IsNaN(previous))
                {
                    e = (item.Lag1 * previous) + (item.InnovationWeight * e);
                }

                _previous[item.Index] = e;
            }

            double z = (item.BetweenWeight * Baseline(item.Index)) + (item.WithinWeight * e);
            values[k] = item.Sample(Probability(z));
        }

        group.BloodPressure?.Order(values);
        return values;
    }

    // Under the independent tier, replaces the blood pressures' values by correlated, ordered ones from the same draws.
    private void SampleTogether(BloodPressureGroup pressures, ReadOnlySpan<MeasuredItem> items, ulong slot, Span<ScaledDecimal> values)
    {
        foreach (int k in pressures.Positions)
        {
            _scores[k] = Score(_patient.Uniform(_providerId, items[k].Scope, slot));
        }

        pressures.Mix(_scores);
        foreach (int k in pressures.Positions)
        {
            values[k] = items[k].Sample(Probability(_scores[k]));
        }

        pressures.Order(values);
    }

    private static double Probability(double score) => Math.Clamp(DeterministicMath.NormalCdf(score), MinProbability, MaxProbability);

    private static double Score(double u) => DeterministicMath.NormalQuantile(Math.Clamp(u, MinProbability, MaxProbability));

    // Draws the baselines of the item's whole baseline group at once, since a correlated mix needs every member's score.
    private double Baseline(int index)
    {
        if (double.IsNaN(_baselines[index]))
        {
            ItemGroup group = _baselineGroups[index];
            ReadOnlySpan<MeasuredItem> members = group.Items;
            Span<double> scores = _baselineScores.AsSpan(0, members.Length);
            for (int k = 0; k < members.Length; k++)
            {
                scores[k] = Score(_patient.Uniform(_providerId, members[k].BaselineScope, BaselineSlot));
            }

            if (_tier == FidelityTier.Correlated)
            {
                group.Correlation?.Mix(scores);
            }

            group.BloodPressure?.Mix(scores);

            for (int k = 0; k < members.Length; k++)
            {
                _baselines[members[k].Index] = scores[k];
            }
        }

        return _baselines[index];
    }
}
