// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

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
/// <para>The estimate is the weights under which each code's expected inclusions, over all parents with their numbers of
/// distinct codes <c>m</c>, equal the observed ones. Successive weighted picks are the order in which independent
/// exponential clocks of rates <c>w_i</c> ring, so code <c>i</c> is among a parent's <c>m</c> exactly when fewer than
/// <c>m</c> other codes ring before it: <c>π_i(m) = ∫ w_i·e^(−w_i·t)·P(K_i(t) &lt; m) dt</c>, with <c>K_i(t)</c> the others
/// rung by <c>t</c> (a sum of independent Bernoulli counts). The integral is summed over <see cref="Nodes"/> instants, and
/// the weights are corrected by <c>ln(1 − observed) / ln(1 − expected)</c> until they settle.</para>
/// <para>A parent whose <c>m</c> is at least the number of codes seen says nothing about the weights (it holds every code)
/// and is left out; without any other parent, the raw frequencies are returned. A code in every parent has no finite
/// estimate, so its observed inclusion is capped at <c>1 − 1 / (2N)</c> for <c>N</c> parents.</para>
/// </remarks>
internal static class DistinctPickWeights
{
    // Instants the clocks are read at, spaced geometrically from almost no code rung to more than any parent holds.
    private const int Nodes = 96;
    private const double FirstRung = 0.01;

    private const int MaxIterations = 60;
    private const double Settled = 1e-7;

    /// <summary>
    /// Returns a share per code index (summing to 1 when any set is non-empty) from the parents' distinct code sets.
    /// </summary>
    /// <param name="codeCount">The number of codes; every index in a set is below it.</param>
    /// <param name="sets">One set of distinct code indices per parent. Results do not depend on the sets' order.</param>
    public static double[] Estimate(int codeCount, IEnumerable<IReadOnlyCollection<int>> sets)
    {
        ArgumentNullException.ThrowIfNull(sets);
        var groups = new SortedDictionary<int, (long Parents, long[] Inclusions)>();
        var totals = new long[codeCount];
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
                totals[code]++;
            }

            groups[set.Count] = (group.Parents + 1, group.Inclusions);
        }

        int codesSeen = totals.Count(count => count > 0);
        (int Picks, long Parents)[] informative = [.. groups.Where(group => group.Key < codesSeen).Select(group => (group.Key, group.Value.Parents))];
        if (informative.Length == 0)
        {
            return Frequencies(totals);
        }

        var inclusions = new long[codeCount];
        foreach ((int picks, _) in informative)
        {
            for (int i = 0; i < codeCount; i++)
            {
                inclusions[i] += groups[picks].Inclusions[i];
            }
        }

        // A single weighted pick per parent: its frequencies are the weights.
        return informative is [(1, _)] ? Frequencies(inclusions) : Fitted(inclusions, informative);
    }

    private static double[] Frequencies(long[] counts)
    {
        long total = counts.Sum();
        return [.. counts.Select(count => total == 0 ? 0 : (double)count / total)];
    }

    // The weights whose expected inclusions are the observed ones; sums run in index order so the bits are fixed.
    private static double[] Fitted(long[] inclusions, (int Picks, long Parents)[] groups)
    {
        long parents = groups.Sum(group => group.Parents);
        double cap = 1 - (0.5 / parents);
        int[] codes = [.. Enumerable.Range(0, inclusions.Length).Where(i => inclusions[i] > 0)];
        double[] observed = [.. codes.Select(i => -DeterministicMath.Log(1 - Math.Min((double)inclusions[i] / parents, cap)))];
        double[] weights = Normalized(observed);
        for (int iteration = 0; iteration < MaxIterations; iteration++)
        {
            double[] expected = Inclusions(weights, groups, parents);
            double[] corrected = Normalized([.. weights.Select((weight, i) => weight * observed[i] / -DeterministicMath.Log(1 - Math.Min(expected[i], cap)))]);
            double change = weights.Zip(corrected, (before, after) => Math.Abs(after - before)).Max();
            weights = corrected;
            if (change < Settled)
            {
                break;
            }
        }

        var shares = new double[inclusions.Length];
        for (int i = 0; i < codes.Length; i++)
        {
            shares[codes[i]] = weights[i];
        }

        return shares;
    }

    private static double[] Normalized(double[] weights)
    {
        double total = weights.Sum();
        return [.. weights.Select(weight => weight / total)];
    }

    // Each code's share of the parents that hold it, for weights summing to 1: the integral of the class remarks, by parts
    // over the nodes, with P(K_i(t) < m) taken as linear between them.
    private static double[] Inclusions(double[] weights, (int Picks, long Parents)[] groups, long parents)
    {
        int mostPicks = groups[^1].Picks;

        // Beyond this many rung on average, fewer than mostPicks rung is negligible; beyond counted, so is any count.
        double lastRung = Spread(mostPicks);
        int counted = Math.Min(weights.Length, (int)Spread((int)lastRung));
        var included = new double[weights.Length];
        var waiting = new double[weights.Length];
        var chance = new double[weights.Length];
        waiting.AsSpan().Fill(1);
        chance.AsSpan().Fill(1);
        var rung = new double[weights.Length];
        var counts = new double[counted + 2];
        var others = new double[counted + 2];

        // The clocks' rates sum to 1, so about t of them have rung by an early t; the last node leaves none unrung that
        // could still matter.
        double step = DeterministicMath.Exp(DeterministicMath.Log(LastInstant(weights, lastRung) / FirstRung) / (Nodes - 1));
        double instant = FirstRung;
        for (int node = 0; node < Nodes; node++, instant *= step)
        {
            double mean = 0;
            for (int i = 0; i < weights.Length; i++)
            {
                rung[i] = 1 - DeterministicMath.Exp(-weights[i] * instant);
                mean += rung[i];
            }

            bool possible = mean <= lastRung;
            if (possible)
            {
                Count(rung, counts, counted);
            }

            for (int i = 0; i < weights.Length; i++)
            {
                double later = possible ? ChanceFewerRung(rung[i], counts, others, counted, groups, parents) : 0;
                included[i] += (waiting[i] - (1 - rung[i])) * (chance[i] + later) / 2;
                waiting[i] = 1 - rung[i];
                chance[i] = later;
            }
        }

        return included;

        static double Spread(int count) => count + (6 * Math.Sqrt(count)) + 8;
    }

    // An instant by which more than rung codes have rung on average, or all but a trace of them.
    private static double LastInstant(double[] weights, double rung)
    {
        double instant = 1;
        while (true)
        {
            double mean = 0;
            foreach (double weight in weights)
            {
                mean += 1 - DeterministicMath.Exp(-weight * instant);
            }

            if (mean > rung || weights.Length - mean < 1e-4)
            {
                return instant;
            }

            instant *= 2;
        }
    }

    // counts[k] = P(k codes rung) for k up to counted, each code i independently with probability rung[i].
    private static void Count(double[] rung, double[] counts, int counted)
    {
        counts.AsSpan().Clear();
        counts[0] = 1;
        for (int i = 0; i < rung.Length; i++)
        {
            for (int k = Math.Min(i + 1, counted); k > 0; k--)
            {
                counts[k] = (counts[k] * (1 - rung[i])) + (counts[k - 1] * rung[i]);
            }

            counts[0] *= 1 - rung[i];
        }
    }

    // The parents' mean chance that fewer than their m codes other than one have rung, that one ringing with probability p:
    // its own Bernoulli count divided out of counts, from the end where the division is stable.
    private static double ChanceFewerRung(double p, double[] counts, double[] others, int counted, (int Picks, long Parents)[] groups, long parents)
    {
        if (p <= 0.5)
        {
            others[0] = counts[0] / (1 - p);
            for (int k = 1; k < groups[^1].Picks; k++)
            {
                others[k] = (counts[k] - (p * others[k - 1])) / (1 - p);
            }
        }
        else
        {
            others[counted] = 0;
            for (int k = counted - 1; k >= 0; k--)
            {
                others[k] = (counts[k + 1] - ((1 - p) * others[k + 1])) / p;
            }
        }

        double fewer = 0;
        double chance = 0;
        int next = 0;
        foreach ((int picks, long group) in groups)
        {
            for (; next < picks; next++)
            {
                fewer += others[next];
            }

            chance += group * fewer;
        }

        return chance / parents;
    }
}
