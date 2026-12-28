// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.DataQuality;

/// <summary>
/// Stateless, seeded fault decisions: a fault is injected into a resource when
/// <c>Uniform(hash(seed, resourceKey, fault)) &lt; probability</c>. Every value is frozen, so a decision, choice or draw
/// is the same on any machine and in any release.
/// </summary>
/// <remarks>
/// Decisions, choices and resource keys each draw from their own <see cref="StableHash"/> domain, never from
/// <see cref="KeyedRandom"/>, so deciding a fault consumes and shifts no other draw. A decision depends only on
/// <c>(seed, resource key, fault)</c> and the fault's probability: deciding or rating another fault changes nothing, the
/// order of calls is irrelevant, and raising a probability only adds faulted resources. Immutable and thread-safe.
/// </remarks>
public sealed class FaultDecisions
{
    // Separate fault decisions, variant choices and resource keys from every other StableHash use. The ASCII spellings
    // are kept from the cohort library; the values are frozen. Draw and Choose share the choice hash: a fault uses one
    // or the other for a resource, never both.
    private const ulong DecisionDomain = 0x636F686F72746664UL;
    private const ulong ChoiceDomain = 0x636F686F72746663UL;
    private const ulong ResourceKeyDomain = 0x636F686F7274726BUL;

    // Spreads the small fault ordinal over the word before mixing, as KeyedRandom does for its slot.
    private const ulong FaultGamma = 0x9E3779B97F4A7C15UL;

    private const double TwoToMinus53 = 1.0 / 9007199254740992.0;

    private readonly ulong _decisionSeed;
    private readonly ulong _choiceSeed;

    /// <summary>Builds the decisions of a run with <paramref name="seed"/>.</summary>
    public FaultDecisions(ulong seed)
    {
        _decisionSeed = StableHash.Mix(seed ^ DecisionDomain);
        _choiceSeed = StableHash.Mix(seed ^ ChoiceDomain);
    }

    /// <summary>
    /// The key of a resource for fault decisions: a hash of a caller-defined <paramref name="discriminator"/> (such as a
    /// resource kind), a <paramref name="scope"/> (such as the owning patient) and a <paramref name="localKey"/> unique
    /// within them, so it is stable across runs and seeds.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="localKey"/> is null.</exception>
    public static ulong ResourceKey(uint discriminator, long scope, string localKey)
    {
        ArgumentNullException.ThrowIfNull(localKey);
        ulong keySeed = StableHash.Mix(ResourceKeyDomain ^ discriminator);
        keySeed = StableHash.Mix(keySeed ^ (ulong)scope);
        return StableHash.Hash64(localKey, keySeed);
    }

    /// <summary>
    /// Decides whether <paramref name="fault"/> is injected into the resource keyed <paramref name="resourceKey"/>: never
    /// at probability 0, always at 1, otherwise when <see cref="Uniform"/> falls below <paramref name="probability"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="fault"/> is not a defined <see cref="FaultKind"/>, or <paramref name="probability"/> is not in [0, 1].
    /// </exception>
    public bool Decide(ulong resourceKey, FaultKind fault, double probability)
    {
        ThrowIfUndefined(fault);
        if (!(probability >= 0 && probability <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(probability), probability, "A fault probability must be in [0, 1].");
        }

        return probability > 0 && (probability >= 1 || Uniform(resourceKey, fault) < probability);
    }

    /// <summary>
    /// Chooses one of <paramref name="count"/> forms of <paramref name="fault"/> (such as one of a unit's variants) for the
    /// resource keyed <paramref name="resourceKey"/>, uniformly and from its own hash domain: the choice depends only on
    /// <c>(seed, resource key, fault, count)</c>, never on probabilities or on whether the fault was decided.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="fault"/> is not a defined <see cref="FaultKind"/>, or <paramref name="count"/> is not positive.
    /// </exception>
    public int Choose(ulong resourceKey, FaultKind fault, int count)
    {
        ThrowIfUndefined(fault);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        // Multiply-shift maps the top 32 bits onto [0, count) with a bias below count / 2^32.
        return (int)(((ChoiceHash(resourceKey, fault) >> 32) * (uint)count) >> 32);
    }

    /// <summary>
    /// A uniform in [0, 1), with 53 random bits, for a value <paramref name="fault"/> draws for the resource keyed
    /// <paramref name="resourceKey"/> (such as a duplicate's re-drawn result). Like a choice, it depends only on
    /// <c>(seed, resource key, fault)</c>.
    /// </summary>
    /// <remarks>
    /// Draw and <see cref="Choose"/> read the same hash, so calling both for the same resource key and fault gives
    /// correlated results: the choice is, to 32 bits, the draw scaled to the count. A fault uses one or the other.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fault"/> is not a defined <see cref="FaultKind"/>.</exception>
    public double Draw(ulong resourceKey, FaultKind fault)
    {
        ThrowIfUndefined(fault);
        return (ChoiceHash(resourceKey, fault) >> 11) * TwoToMinus53;
    }

    /// <summary>The uniform in [0, 1), with 53 random bits, that decides <paramref name="fault"/> for <paramref name="resourceKey"/>.</summary>
    internal double Uniform(ulong resourceKey, FaultKind fault)
    {
        ulong h = StableHash.Mix(_decisionSeed ^ resourceKey);
        h = StableHash.Mix(h ^ unchecked(((ulong)fault + 1) * FaultGamma));
        return (h >> 11) * TwoToMinus53;
    }

    // FaultKind is contiguous from 0, so one unsigned compare rejects every undefined value; cheap enough for the cohort's
    // per-resource, per-fault calls.
    private static void ThrowIfUndefined(FaultKind fault)
    {
        if ((uint)fault > (uint)FaultKind.BoilerplateNarrative)
        {
            throw new ArgumentOutOfRangeException(nameof(fault), fault, "The fault is not a defined FaultKind.");
        }
    }

    private ulong ChoiceHash(ulong resourceKey, FaultKind fault)
    {
        ulong h = StableHash.Mix(_choiceSeed ^ resourceKey);
        return StableHash.Mix(h ^ unchecked(((ulong)fault + 1) * FaultGamma));
    }
}
