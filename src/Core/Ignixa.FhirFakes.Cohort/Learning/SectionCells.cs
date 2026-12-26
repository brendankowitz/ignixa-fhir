// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Builds one learned section cell by cell under the hygiene policy, counting the cells it suppresses. A cell is one
/// emitted statistic resting on a set of distinct patients: a quantile table, one category of a categorical, or a share.
/// A cell resting on no patient is not a cell (nothing is written or counted); one resting on fewer than
/// <see cref="LearnOptions.MinPatientsPerCell"/> patients is suppressed: not written, and counted. Numbers are rounded
/// half away from zero to a fixed number of decimals per quantity, so output is identical on every machine. A written
/// distribution sets every other family's field to <see langword="null"/>, so merging the layer over a model replaces
/// that model's distribution, whatever its family, instead of leaving, say, a <c>const</c> value beside learned knots.
/// </summary>
internal sealed class SectionCells(LearnOptions options)
{
    /// <summary>The most knots a learned quantile table has; thinner items get fewer (<see cref="QuantileTable"/>).</summary>
    public const int KnotCount = 33;

    /// <summary>Decimals of a learned share or categorical weight.</summary>
    public const int ShareDecimals = 4;

    // Every family's own field of a distribution (DistributionSpec), so a written one can clear the others.
    private static readonly string[] FamilyFields = ["value", "knots", "weights", "components"];

    private readonly int _minPatients = options.MinPatientsPerCell;

    /// <summary>The section built so far; written by the analyzer only when it is not empty.</summary>
    public JsonObject Section { get; } = [];

    /// <summary>Cells suppressed so far.</summary>
    public long SuppressedCells { get; private set; }

    /// <summary>A sketch at <see cref="QuantileSketch.DefaultCapacity"/> whose knot windows rest on
    /// <see cref="LearnOptions.MinPatientsPerCell"/> patients, as <see cref="Quantiles"/> and <see cref="QuantileTable"/> require.</summary>
    public QuantileSketch NewSketch() => new(QuantileSketch.DefaultCapacity, _minPatients);

    /// <summary>
    /// Writes <see cref="QuantileTable"/> of <paramref name="values"/> at <paramref name="property"/> unless the table is
    /// suppressed or empty; returns whether it was written. A table of counts names the <paramref name="least"/> value one
    /// can have (no event, one stay), and is suppressed too when the patients above it are some but too few, as
    /// <see cref="Share"/> is by its hits: against a value everyone else has, theirs could be read off the top knots.
    /// </summary>
    public bool Quantiles(string property, QuantileSketch values, int patients, int decimals, double? least = null)
    {
        if (least is { } floor && patients >= _minPatients && IsThin(values.DistinctPatientsAbove(floor)))
        {
            SuppressedCells++;
            return false;
        }

        if (QuantileTable(values, patients, decimals) is not { } table)
        {
            return false;
        }

        Section[property] = table;
        return true;
    }

    /// <summary>
    /// Returns <paramref name="values"/> as <c>{"family":"quantiles","knots":[...]}</c>, with <c>value</c>,
    /// <c>weights</c> and <c>components</c> explicitly <c>null</c>, or <see langword="null"/> when the table rests on too
    /// few patients (counted as suppressed) or has no values. The table's resolution is limited by its distinct patients:
    /// <c>min(KnotCount, patients / MinPatientsPerCell + 1)</c> knots, so each knot interval rests on at least
    /// <c>MinPatientsPerCell</c> patients however many values each contributes, and each knot is the mean of a window of
    /// values resting on <c>MinPatientsPerCell</c> distinct patients (<see cref="QuantileSketch.WindowedKnots"/>), not one
    /// patient's values.
    /// </summary>
    /// <param name="values">A sketch from <see cref="NewSketch"/>, fed every value with its patient.</param>
    /// <param name="patients">The distinct patients of the values; only <c>min(patients, 32 * MinPatientsPerCell)</c>
    /// matters, so a capped count serves.</param>
    /// <param name="decimals">Decimals the knots are rounded to.</param>
    public JsonObject? QuantileTable(QuantileSketch values, int patients, int decimals)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.PatientsPerWindow != _minPatients)
        {
            throw new ArgumentException("The sketch's knot windows must rest on MinPatientsPerCell patients; create it with NewSketch.", nameof(values));
        }

        if (!Admit(patients) || values.Count == 0)
        {
            return null;
        }

        // Admit guarantees patients >= _minPatients, so at least 2 knots.
        int knotCount = Math.Min(KnotCount, (patients / _minPatients) + 1);
        var knots = new JsonArray();
        foreach (double knot in values.WindowedKnots(knotCount))
        {
            knots.Add(Round(knot, decimals));
        }

        return Distribution("quantiles", "knots", knots);
    }

    /// <summary>
    /// Writes <c>{"family":"categorical","weights":{...}}</c>, with <c>value</c>, <c>knots</c> and <c>components</c>
    /// explicitly <c>null</c>, at <paramref name="property"/> over the closed code set
    /// <paramref name="codes"/>: each code resting on enough patients is weighted by its share of the written codes'
    /// observations; each thinner code is a suppressed cell and, like an unobserved code, weighted 0. Every code is
    /// written, so merging the layer over a model replaces that model's weights instead of adding to them. Nothing is
    /// written when no code is kept. Returns the observations of the kept codes, 0 when nothing was written.
    /// </summary>
    /// <param name="property">The section property.</param>
    /// <param name="codes">The closed code set; observations of other categories are ignored.</param>
    /// <param name="observed">Observations (the weight basis) and distinct patients per category.</param>
    public long Categorical(string property, IEnumerable<string> codes, CategoryTally observed)
    {
        var kept = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (string code in codes)
        {
            (long observations, int patients) = observed.Get(code);
            kept[code] = Admit(patients) ? observations : 0;
        }

        long total = kept.Values.Sum();
        if (total == 0)
        {
            return 0;
        }

        var weights = new JsonObject();
        foreach ((string code, long observations) in kept)
        {
            weights[code] = Round((double)observations / total, ShareDecimals);
        }

        Section[property] = Distribution("categorical", "weights", weights);
        return total;
    }

    /// <summary>
    /// Writes <paramref name="hits"/> / <paramref name="trials"/> at <paramref name="property"/>. The share is one cell
    /// resting on all its patients, suppressed when they are too few, or when the patients with a hit, or the patients
    /// with a miss, are some but too few: either would disclose a small group. Returns whether it was written.
    /// </summary>
    public bool Share(string property, long hits, long trials, int patients, int patientsWithHit, int patientsWithMiss)
    {
        if (ShareValue(hits, trials, patients, patientsWithHit, patientsWithMiss) is not { } share)
        {
            return false;
        }

        Section[property] = share;
        return true;
    }

    /// <summary>
    /// Returns the share <see cref="Share"/> writes, rounded to <paramref name="decimals"/>, or <see langword="null"/> when
    /// it is suppressed (counted) or has no trials. Patient counts may be capped at <see cref="LearnOptions.MinPatientsPerCell"/> or above.
    /// </summary>
    public double? ShareValue(long hits, long trials, int patients, int patientsWithHit, int patientsWithMiss, int decimals = ShareDecimals)
    {
        if (trials == 0 || !Admit(patients))
        {
            return null;
        }

        if (IsThin(patientsWithHit) || IsThin(patientsWithMiss))
        {
            SuppressedCells++;
            return null;
        }

        return Round((double)hits / trials, decimals);
    }

    /// <summary>
    /// Whether <paramref name="values"/> differ from their most common one in some patients but too few, so a statistic of
    /// how they vary would describe those patients alone.
    /// </summary>
    public bool VariesInTooFew(IReadOnlyCollection<(double Value, ulong? Patient)> values)
    {
        double most = values.CountBy(entry => entry.Value).OrderByDescending(entry => entry.Value).ThenBy(entry => entry.Key).First().Key;
        return IsThin(values.Where(entry => entry.Value != most && entry.Patient is not null).Select(entry => entry.Patient).Distinct().Count());
    }

    /// <summary>Counts one cell as suppressed: a cell resting on patients that is withheld for a reason of its own.</summary>
    public void Suppress() => SuppressedCells++;

    /// <summary>Whether a cell on <paramref name="patients"/> may be written; counts it as suppressed when not.</summary>
    public bool Admit(int patients)
    {
        if (patients == 0)
        {
            return false;
        }

        if (patients < _minPatients)
        {
            SuppressedCells++;
            return false;
        }

        return true;
    }

    /// <summary>
    /// A distribution of <paramref name="family"/> whose own field <paramref name="field"/> is
    /// <paramref name="value"/>, every other family's field explicitly <c>null</c>.
    /// </summary>
    public static JsonObject Distribution(string family, string field, JsonNode value)
    {
        var distribution = new JsonObject { ["family"] = family };
        foreach (string other in FamilyFields)
        {
            distribution[other] = other == field ? value : null;
        }

        return distribution;
    }

    /// <summary>Rounds half away from zero to <paramref name="decimals"/> (0 to 15) without ever giving -0.</summary>
    public static double Round(double value, int decimals) => Math.Round(value, decimals, MidpointRounding.AwayFromZero) + 0.0;

    /// <summary>Whether <paramref name="patients"/> are some, but too few for a cell.</summary>
    public bool IsThin(int patients) => patients > 0 && patients < _minPatients;
}
