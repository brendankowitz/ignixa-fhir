// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Counts observations and capped distinct patients per text value of one catalog entry (a display, a unit string, a
/// specimen type with its display), so only text resting on enough patients is ever written: whitelisted catalog text,
/// never free text of a few patients. Memory grows with the distinct texts seen (one entry each), which for catalog
/// displays and units is a handful per code. Not thread-safe.
/// </summary>
/// <typeparam name="TText">The text: a string, or a tuple of strings, whose default equality is ordinal.</typeparam>
/// <param name="minPatients">The patients a text must rest on to be whitelisted.</param>
/// <param name="order">Orders texts for ties; must be consistent with equality and independent of culture.</param>
internal sealed class TextTally<TText>(int minPatients, IComparer<TText> order)
    where TText : notnull
{
    private readonly Dictionary<TText, (long Observations, PatientCounter Patients)> _texts = [];

    /// <summary>The distinct texts counted.</summary>
    public int Count => _texts.Count;

    /// <summary>Counts one observation of <paramref name="text"/>, by <paramref name="patient"/> when known.</summary>
    public void Add(TText text, ulong? patient)
    {
        (long observations, PatientCounter patients) = Entry(text);
        if (patient is { } key)
        {
            patients.Add(key);
        }

        _texts[text] = (observations + 1, patients);
    }

    /// <summary>Counts <paramref name="observations"/> of <paramref name="text"/> by the patients of <paramref name="patients"/>.</summary>
    public void Add(TText text, long observations, PatientCounter patients)
    {
        (long existing, PatientCounter counter) = Entry(text);
        counter.UnionWith(patients);
        _texts[text] = (existing + observations, counter);
    }

    /// <summary>
    /// Gets the whitelisted text (resting on at least the threshold of patients) with the most observations, the first in
    /// the tally's order on a tie, among the texts <paramref name="eligible"/> accepts (all when null); false when none is
    /// whitelisted.
    /// </summary>
    public bool TryBest([MaybeNullWhen(false)] out TText best, Func<TText, bool>? eligible = null)
    {
        best = default;
        bool found = false;
        long most = 0;
        foreach ((TText text, (long observations, PatientCounter patients)) in _texts)
        {
            if (patients.Count >= minPatients
                && (eligible is null || eligible(text))
                && (!found || observations > most || (observations == most && order.Compare(text, best!) < 0)))
            {
                best = text;
                most = observations;
                found = true;
            }
        }

        return found;
    }

    /// <summary>Each whitelisted text's share of the whitelisted texts' observations, ordinal by text; empty when none.</summary>
    public SortedDictionary<TText, double> Shares(int decimals)
    {
        var whitelisted = new SortedDictionary<TText, long>(order);
        foreach ((TText text, (long observations, PatientCounter patients)) in _texts)
        {
            if (patients.Count >= minPatients)
            {
                whitelisted[text] = observations;
            }
        }

        long total = whitelisted.Values.Sum();
        var shares = new SortedDictionary<TText, double>(order);
        foreach ((TText text, long observations) in whitelisted)
        {
            shares[text] = SectionCells.Round((double)observations / total, decimals);
        }

        return shares;
    }

    /// <summary>Every text with its observations and capped patients, in the tally's order.</summary>
    public IEnumerable<(TText Text, long Observations, PatientCounter Patients)> Entries() =>
        _texts.OrderBy(entry => entry.Key, order).Select(entry => (entry.Key, entry.Value.Observations, entry.Value.Patients));

    private (long Observations, PatientCounter Patients) Entry(TText text) =>
        _texts.TryGetValue(text, out (long, PatientCounter) entry) ? entry : (0, new PatientCounter(minPatients));
}
