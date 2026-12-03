// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Estimates the pick weights of a catalog whose codes the engine draws without repeats within a parent (conditions per
/// encounter, home medications per ED visit, organisms per culture, antibiotics per organism): picking a parent's
/// <c>m</c> codes one by one with probability proportional to weight among the codes not yet taken. Raw frequencies
/// flatten such weights toward uniform (a heavy code cannot be picked twice), so a learned frequency would not
/// regenerate the corpus.
/// </summary>
/// <remarks>
/// <para>Parents are grouped by their number of distinct codes <c>m</c>. A group with <c>m = 1</c> is one weighted pick,
/// so its frequencies are the weights. For <c>m ≥ 2</c> the estimate inverts Wallenius' approximation of the expected
/// inclusion of each code in <c>m</c> sequential weighted draws without replacement, <c>1 − π_i = θ^(w_i)</c> for a θ
/// shared by every code: weights are proportional to <c>−ln(1 − π̂_i)</c>, with each observed inclusion share π̂ capped
/// at <c>1 − 1 / (2N)</c> for a group of <c>N</c> parents. A group whose <c>m</c> is at least the number of codes seen
/// is uninformative (it holds every code whatever the weights) and is skipped. The groups' normalized estimates are
/// averaged, weighted by their parents. Without any informative group, the raw frequencies are returned.</para>
/// <para>The approximation is close for catalogs much larger than <c>m</c>, the usual case for real corpora; on
/// catalogs of a handful of codes picked nearly exhaustively its shares are off by up to about 0.03, against up to an
/// order of magnitude more for raw frequencies.</para>
/// </remarks>
internal static class DistinctPickWeights
{
    /// <summary>
    /// Returns a share per code index (summing to 1 when any set is non-empty) from the parents' distinct code sets.
    /// </summary>
    /// <param name="codeCount">The number of codes; every index in a set is below it.</param>
    /// <param name="sets">One set of distinct code indices per parent. Results do not depend on the sets' order.</param>
    public static double[] Estimate(int codeCount, IEnumerable<IReadOnlyCollection<int>> sets)
    {
        ArgumentNullException.ThrowIfNull(sets);
        var groups = new SortedDictionary<int, (long Parents, long[] Inclusions)>();
        var seen = new bool[codeCount];
        foreach (IReadOnlyCollection<int> set in sets)
        {
            if (set.Count == 0)
            {
                continue;
            }

            if (!groups.TryGetValue(set.Count, out (long Parents, long[] Inclusions) group))
            {
                group = (0, new long[codeCount]);
            }

            foreach (int code in set)
            {
                group.Inclusions[code]++;
                seen[code] = true;
            }

            groups[set.Count] = (group.Parents + 1, group.Inclusions);
        }

        int codesSeen = seen.Count(flag => flag);
        var shares = new double[codeCount];
        long informativeParents = 0;
        foreach ((int m, (long parents, long[] inclusions)) in groups)
        {
            if (m >= codesSeen)
            {
                continue;
            }

            double[] estimate = m == 1 ? Frequencies(inclusions) : Inverted(inclusions, parents);
            for (int i = 0; i < codeCount; i++)
            {
                shares[i] += parents * estimate[i];
            }

            informativeParents += parents;
        }

        if (informativeParents == 0)
        {
            var totals = new long[codeCount];
            foreach ((_, (_, long[] inclusions)) in groups)
            {
                for (int i = 0; i < codeCount; i++)
                {
                    totals[i] += inclusions[i];
                }
            }

            return Frequencies(totals);
        }

        for (int i = 0; i < codeCount; i++)
        {
            shares[i] /= informativeParents;
        }

        return shares;
    }

    private static double[] Frequencies(long[] counts)
    {
        long total = counts.Sum();
        return [.. counts.Select(count => total == 0 ? 0 : (double)count / total)];
    }

    // Weights proportional to -ln(1 - inclusion share), normalized; summed in index order so the bits are fixed.
    private static double[] Inverted(long[] inclusions, long parents)
    {
        double cap = 1 - (0.5 / parents);
        var weights = new double[inclusions.Length];
        double total = 0;
        for (int i = 0; i < inclusions.Length; i++)
        {
            double included = Math.Min((double)inclusions[i] / parents, cap);
            weights[i] = included > 0 ? -DeterministicMath.Log(1 - included) : 0;
            total += weights[i];
        }

        for (int i = 0; i < weights.Length; i++)
        {
            weights[i] /= total;
        }

        return weights;
    }
}
