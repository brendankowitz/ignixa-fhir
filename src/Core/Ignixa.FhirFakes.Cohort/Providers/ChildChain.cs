// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// A <see cref="ChainSpec"/> ready to sample: how many children one parent has. Rounding is IEEE half away from zero,
/// identical on every machine.
/// </summary>
internal sealed class ChildChain
{
    private readonly double _share;
    private readonly IDistribution _children;

    private ChildChain(double share, IDistribution children)
    {
        _share = share;
        _children = children;
    }

    /// <summary>Builds chain <paramref name="name"/> of a validated model, or <see langword="null"/> when it is absent.</summary>
    public static ChildChain? Create(IReadOnlyDictionary<string, ChainSpec> chains, string name) =>
        chains.TryGetValue(name, out ChainSpec? chain)
            ? new ChildChain(chain.Share, DistributionFactory.Create(chain.Children, $"{ModelPath.Property("$.chains", name)}.children"))
            : null;

    /// <summary>
    /// Whether a parent with chain draw <paramref name="u"/> has any children: true for a share of parents, the chain's
    /// own or <paramref name="share"/> when a parent's catalog entry overrides it. Each parent has its own draw, so the
    /// share is stateless per parent.
    /// </summary>
    public bool HasChildren(double u, double? share = null) => u < (share ?? _share);

    /// <summary>The children of a parent that has any, for draw <paramref name="u"/>: rounded, and at least 1 by validation.</summary>
    /// <exception cref="OverflowException">The rounded count exceeds <see cref="int.MaxValue"/>.</exception>
    public int Count(double u) => checked((int)Math.Round(_children.Sample(u), MidpointRounding.AwayFromZero));
}
