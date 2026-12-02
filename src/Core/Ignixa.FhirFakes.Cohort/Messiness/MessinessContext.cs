// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Messiness;

/// <summary>
/// Decides, statelessly, whether a fault is injected into a resource: the fault is injected when
/// <c>Uniform(hash(seed, resourceKey, fault)) &lt; min(1, rate(kind, fault) * scale)</c>. Values are frozen.
/// </summary>
/// <remarks>
/// A decision draws from its own hash domain, never from <see cref="KeyedRandom"/>, so deciding (or rating) a fault never
/// consumes or shifts a provider's draws, and each decision depends only on <c>(seed, resource key, fault)</c> and that
/// fault's rate: rating another fault or kind changes nothing, and raising a rate only adds faulted resources. Immutable.
/// </remarks>
internal sealed class MessinessContext
{
    // Separate fault decisions, variant choices and resource keys from every other StableHash use.
    private const ulong DecisionDomain = 0x636F686F72746664UL;
    private const ulong ChoiceDomain = 0x636F686F72746663UL;
    private const ulong ResourceKeyDomain = 0x636F686F7274726BUL;

    // Spreads the small fault ordinal over the word before mixing, as KeyedRandom does for its slot.
    private const ulong FaultGamma = 0x9E3779B97F4A7C15UL;

    private const double TwoToMinus53 = 1.0 / 9007199254740992.0;

    // Marks a (kind, fault) pair outside the catalogue.
    private const double NotApplicable = -1;

    private static readonly int FaultCount = FaultCatalogue.All.Count;

    private readonly ulong _decisionSeed;
    private readonly ulong _choiceSeed;

    // Effective probability min(1, rate * scale) by [kind * FaultCount + fault]; NotApplicable outside the catalogue.
    private readonly double[] _probabilities;

    // By kind: whether any fault has a positive probability, so unrated kinds skip resource keys and decisions entirely.
    private readonly bool[] _rated;

    /// <summary>Builds the decisions of a run with <paramref name="seed"/> under <paramref name="model"/>'s <c>messiness</c> section.</summary>
    public MessinessContext(ulong seed, EffectiveModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _decisionSeed = StableHash.Mix(seed ^ DecisionDomain);
        _choiceSeed = StableHash.Mix(seed ^ ChoiceDomain);
        _probabilities = new double[ResourceKinds.All.Count * FaultCount];
        _rated = new bool[ResourceKinds.All.Count];
        Array.Fill(_probabilities, NotApplicable);
        foreach (FaultEntry entry in FaultCatalogue.All)
        {
            foreach (ResourceKind kind in entry.AppliesTo)
            {
                _probabilities[Index(kind, entry.Kind)] = 0;
            }
        }

        MessinessSection messiness = model.Model.Messiness;
        foreach ((string faultName, IReadOnlyDictionary<string, double> rates) in messiness.Faults)
        {
            // The model was validated, so every name is catalogued and every kind is one its fault applies to.
            if (!FaultCatalogue.TryGetByName(faultName, out FaultEntry? fault))
            {
                throw new InvalidOperationException($"The validated model rates the uncatalogued fault '{faultName}'.");
            }

            foreach ((string kindName, double rate) in rates)
            {
                if (!ResourceKinds.TryGetByName(kindName, out ResourceKindInfo? kind))
                {
                    throw new InvalidOperationException($"The validated model rates fault '{faultName}' on the unknown kind '{kindName}'.");
                }

                double probability = Math.Min(1, rate * messiness.Scale);
                _probabilities[Index(kind.Kind, fault.Kind)] = probability;
                _rated[(int)kind.Kind] |= probability > 0;
            }
        }
    }

    /// <summary>
    /// The key of a patient's resource for fault decisions: a hash of its kind, its patient and the local key its id is
    /// derived from (the <c>localKey</c> passed to <see cref="PatientContext.Id"/>), so it is stable across runs and seeds.
    /// </summary>
    public static ulong ResourceKey(ResourceKind kind, long patient, string localKey)
    {
        ulong keySeed = StableHash.Mix(ResourceKeyDomain ^ (uint)kind);
        keySeed = StableHash.Mix(keySeed ^ (ulong)patient);
        return StableHash.Hash64(localKey, keySeed);
    }

    /// <summary>
    /// Whether any fault can be injected into a resource of <paramref name="kind"/>: false when the model rates none for
    /// it or the scale is 0, in which case <see cref="Decide"/> is false for every fault and resource of the kind.
    /// </summary>
    public bool Rates(ResourceKind kind)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)kind, (uint)_rated.Length, nameof(kind));
        return _rated[(int)kind];
    }

    /// <summary>Decides whether <paramref name="fault"/> is injected into the resource of <paramref name="kind"/> keyed <paramref name="resourceKey"/>.</summary>
    /// <exception cref="ArgumentException"><paramref name="fault"/> does not apply to <paramref name="kind"/> in the catalogue.</exception>
    public bool Decide(ResourceKind kind, ulong resourceKey, FaultKind fault)
    {
        double probability = _probabilities[Index(kind, fault)];
        if (probability < 0)
        {
            throw new ArgumentException($"Fault {fault} does not apply to kind {kind}; see {nameof(FaultCatalogue)}.", nameof(fault));
        }

        return probability > 0 && (probability >= 1 || Uniform(resourceKey, fault) < probability);
    }

    /// <summary>
    /// Chooses one of <paramref name="count"/> forms of <paramref name="fault"/> (such as one of a unit's variants) for the
    /// resource keyed <paramref name="resourceKey"/>, uniformly and from its own hash domain: the choice depends only on
    /// <c>(seed, resource key, fault, count)</c>, never on rates or on whether the fault was decided.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is not positive.</exception>
    public int Choose(ulong resourceKey, FaultKind fault, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        // Multiply-shift maps the top 32 bits onto [0, count) with a bias below count / 2^32.
        return (int)(((ChoiceHash(resourceKey, fault) >> 32) * (uint)count) >> 32);
    }

    /// <summary>
    /// A uniform in [0, 1), with 53 random bits, for a value <paramref name="fault"/> draws for the resource keyed
    /// <paramref name="resourceKey"/> (such as a duplicate's re-drawn result), from the same hash as <see cref="Choose"/>: a
    /// fault uses one or the other. Like a choice, it depends only on <c>(seed, resource key, fault)</c>.
    /// </summary>
    public double Draw(ulong resourceKey, FaultKind fault) => (ChoiceHash(resourceKey, fault) >> 11) * TwoToMinus53;

    /// <summary>The uniform in [0, 1), with 53 random bits, that decides <paramref name="fault"/> for <paramref name="resourceKey"/>.</summary>
    internal double Uniform(ulong resourceKey, FaultKind fault)
    {
        ulong h = StableHash.Mix(_decisionSeed ^ resourceKey);
        h = StableHash.Mix(h ^ unchecked(((ulong)fault + 1) * FaultGamma));
        return (h >> 11) * TwoToMinus53;
    }

    private ulong ChoiceHash(ulong resourceKey, FaultKind fault)
    {
        ulong h = StableHash.Mix(_choiceSeed ^ resourceKey);
        return StableHash.Mix(h ^ unchecked(((ulong)fault + 1) * FaultGamma));
    }

    // The fault is checked against the catalogue size (an out-of-range fault would alias the next kind's slot), the kind
    // against the table itself.
    private int Index(ResourceKind kind, FaultKind fault)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)fault, (uint)FaultCount, nameof(fault));
        int index = ((int)kind * FaultCount) + (int)fault;
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_probabilities.Length, nameof(kind));
        return index;
    }
}
