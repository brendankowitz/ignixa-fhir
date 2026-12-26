// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Learns the <c>panels</c> section from lab observations grouped into draws by the Specimen they reference: re-weights
/// the base model's panels when they explain the corpus's draws, and otherwise derives panels from the corpus's own
/// co-drawn codes, which replace the base panels. Each panel gets a <c>weight</c>, its share of lab draws, and, where
/// supported, a <c>correlation</c> matrix. Not thread-safe.
/// </summary>
/// <remarks>
/// <para>Draws: a lab observation with a coded <c>code</c>, a numeric <c>valueQuantity.value</c> that is not a catalogued
/// fault (<see cref="FhirQuantity.TryMeasurement"/>; implausible readings, <see cref="FaultCensus.PlausibleBound"/>, are
/// left out of correlations) and a <c>specimen</c> reference joins the draw of that specimen; others count in
/// <c>support.panels</c> (<c>uncodedRecords</c>, <c>recordsWithoutValue</c>, <c>recordsWithoutSpecimen</c>), and
/// <c>recordsOutsidePanels</c> counts the joining records whose code is in no base panel. A code repeated within a draw
/// keeps its lowest value (<c>repeatedCodes</c>). A draw is assigned to the panel sharing the most of its codes, then the
/// one missing the fewest items, then the first by ordinal name; a draw sharing no code with any panel is assigned to
/// none (<c>unassignedDraws</c>).</para>
/// <para>Definitions (<c>support.panels.definitions</c>): the base panels explain the corpus when the draws assigned to
/// those resting on at least <see cref="LearnOptions.MinPatientsPerCell"/> patients (<c>drawsOnBasePanels</c>) are at
/// least half the sampled draws. Then (<c>"base"</c>) every base panel is written with its weight, the share of those
/// draws (a thinner panel is a suppressed cell weighted 0), so merged over the base model the learned weights replace the
/// base weights and the base items stay. Otherwise (<c>"corpus"</c>), as for a corpus coding its labs in a code system of
/// its own, panels are derived from the draws: each draw's code set is its codes that the items analyzer wrote to
/// <c>items.lab</c> (<see cref="ItemAnalyzer.LearnedLabCodes"/>; a code the catalog suppresses is never a panel item, and
/// a draw left with none counts in <c>drawsWithoutLearnedItems</c>); every code set resting on at least
/// <c>MinPatientsPerCell</c> patients is a panel (a thinner one is a suppressed cell whose draws are assigned like any
/// other), named <c>learned-01</c>, <c>learned-02</c>, … by descending draws, then by its ordinal code sequence, its items
/// in ordinal order and its weight the share of the draws assigned to the derived panels. The section then sets every base
/// panel to <c>null</c> and writes each derived panel whole (items, weight, and correlation or <c>null</c>), so merged over
/// the base model the derived panels replace the base panels. Base lab items stay in a merged <c>items.lab</c> but, in no
/// panel, are never drawn (<c>LearnedLayer</c> removes them when the learned catalog replaces the base catalog). When no
/// code set is supported, the base panels are re-weighted as far as the draws support them. A learner verifying a sample
/// of the base model (<c>ModelLearner.ForVerification</c>) never derives: its panels must be the model's to compare.</para>
/// <para>Correlations: an item may be in only one panel with a matrix. Panels are visited with those the base model gives
/// a matrix first (their items are taken, as the base matrix stays when the learned one is suppressed), then by name; a
/// panel of two or more items none of which is taken has each pair of items correlated over its draws measuring both:
/// Spearman's rank correlation ρ, mapped to the normal-score correlation the model holds by <c>2·sin(π·ρ/6)</c> (exact for
/// jointly normal scores, which the engine draws) and rounded to <see cref="SectionCells.ShareDecimals"/>; a learned matrix
/// takes its items. The matrix is written whole or not at all: a pair resting on too few patients is a suppressed cell, as
/// is an item whose values differ from their most common one in too few (<see cref="SectionCells.VariesInTooFew"/>), a
/// pair whose values do not vary counts in <c>undefinedCorrelations</c>, and either keeps the base matrix (none for a
/// derived panel). Pairwise estimates need not form a positive-definite matrix, so a matrix that is not is shrunk toward
/// the identity, <c>(1 − λ)·R + λ·I</c> for λ = 0.05, 0.10, … until it is (λ = 1 at worst); λ is recorded in
/// <c>support.panels.shrunk.&lt;panel&gt;</c>.</para>
/// <para>Memory: a bottom-k sample of draws, the <see cref="DefaultSampleCapacity"/> (or given capacity) specimens with
/// the smallest specimen-id hashes, each with one value per distinct code, plus one entry per distinct sampled code; a
/// specimen is admitted on its first observation, and since the admission threshold only falls, a sampled draw has all its
/// observations. The sample, and so every result, depends only on the multiset of records; specimen ids whose 64-bit
/// hashes collide merge into one draw. Weights, definitions and correlations are estimated on the sample, which holds every
/// draw of a small corpus.</para>
/// </remarks>
internal sealed class PanelAnalyzer : IModelSectionAnalyzer
{
    /// <summary>The <c>support.panels</c> property counting the draws sampled.</summary>
    public const string SampledDrawsProperty = "sampledDraws";

    /// <summary>The draws sampled by default: enough for weights within ±0.01 and correlations within about ±0.02.</summary>
    public const int DefaultSampleCapacity = 1 << 15;

    // The prefix of a derived panel's name, followed by its rank, two digits or more.
    private const string DerivedPrefix = "learned-";

    private const ulong SpecimenSeed = 0x7370_6563_696D_656E; // "specimen"
    private const string SpecimenType = "Specimen";
    private const int ShrinkSteps = 20;
    private const string BaseDefinitions = "base";
    private const string CorpusDefinitions = "corpus";

    // Code sequences compared element by element, ordinally, a prefix first.
    private static readonly Comparer<string[]> SequenceOrder = Comparer<string[]>.Create((x, y) =>
    {
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            if (string.CompareOrdinal(x[i], y[i]) is var order and not 0)
            {
                return order;
            }
        }

        return x.Length.CompareTo(y.Length);
    });

    private readonly (string Name, string[] Items, bool HasMatrix)[] _base;
    private readonly HashSet<string> _baseCodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _codes = new(StringComparer.Ordinal);
    private readonly List<string> _codeNames = [];
    private readonly int _capacity;
    private readonly FaultCensus _faults;
    private readonly ItemAnalyzer _items;
    private readonly bool _derivePanels;
    private readonly SectionSupport _support = new();
    private readonly Dictionary<ulong, Draw> _draws = [];
    private readonly PriorityQueue<ulong, ulong> _largest = new(Comparer<ulong>.Create((x, y) => y.CompareTo(x)));
    private long _uncodedRecords;
    private long _recordsWithoutValue;
    private long _recordsWithoutSpecimen;
    private long _recordsOutsidePanels;

    /// <summary>Creates the analyzer for <paramref name="panels"/>, the validated base model's panel definitions.</summary>
    /// <param name="panels">The base model's panels.</param>
    /// <param name="faults">The learner's fault census, which knows each item's implausible readings once every record is seen.</param>
    /// <param name="items">The learner's items analyzer, which must complete before this one: derived panels list only
    /// the lab codes it wrote.</param>
    /// <param name="sampleCapacity">The most draws sampled; at least 1.</param>
    /// <param name="derivePanels">Whether panels may be derived from the corpus when the base panels do not explain its
    /// draws; false only weighs the base panels, as verifying a sample of the base model needs.</param>
    public PanelAnalyzer(
        IReadOnlyDictionary<string, PanelSpec> panels, FaultCensus faults, ItemAnalyzer items, int sampleCapacity = DefaultSampleCapacity, bool derivePanels = true)
    {
        ArgumentNullException.ThrowIfNull(panels);
        ArgumentNullException.ThrowIfNull(faults);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleCapacity, 1);
        _faults = faults;
        _items = items;
        _capacity = sampleCapacity;
        _derivePanels = derivePanels;
        _base = [.. panels.OrderBy(panel => panel.Key, StringComparer.Ordinal).Select(panel => (panel.Key, panel.Value.Items.ToArray(), panel.Value.Correlation is not null))];
        _baseCodes.UnionWith(_base.SelectMany(panel => panel.Items));
    }

    public string Section => "panels";

    public void Observe(ResourceKind kind, JsonElement resource)
    {
        if (kind != ResourceKind.LabObservation)
        {
            return;
        }

        _support.Count(resource);
        if (!FhirCoding.TryFirst(resource, "code", out string code, out _))
        {
            _uncodedRecords++;
            return;
        }

        if (!FhirQuantity.TryMeasurement(resource, out _, out double value, out _))
        {
            _recordsWithoutValue++;
            return;
        }

        if (FhirReference.IdOf(resource, "specimen", SpecimenType) is not { Length: > 0 } specimen)
        {
            _recordsWithoutSpecimen++;
            return;
        }

        if (!_baseCodes.Contains(code))
        {
            _recordsOutsidePanels++;
        }

        ulong key = StableHash.Hash64(specimen, SpecimenSeed);
        if (!_draws.TryGetValue(key, out Draw? draw))
        {
            if (!TryAdmit(key))
            {
                return;
            }

            draw = new Draw();
            _draws.Add(key, draw);
        }

        // Indices follow arrival order, so nothing written may depend on them: they only stand in for their codes.
        if (!_codes.TryGetValue(code, out int codeIndex))
        {
            codeIndex = _codeNames.Count;
            _codes.Add(code, codeIndex);
            _codeNames.Add(code);
        }

        draw.Add(codeIndex, value, PatientKeys.TryGet(resource, out ulong patient) ? patient : null);
    }

    public void Complete(JsonObject modelOut, LearnOptions options)
    {
        Draw[] draws = [.. _draws.OrderBy(entry => entry.Key).Select(entry => entry.Value)];

        var cells = new SectionCells(options);
        Panel[] panels = [.. _base.Select(panel => new Panel(panel.Name, panel.Items, Positions(panel.Items), panel.HasMatrix))];
        Weighing weighing = Weigh(cells, panels, draws);
        long drawsOnBasePanels = weighing.Total;
        bool isDerived = false;
        long drawsWithoutLearnedItems = 0;
        if (_derivePanels && drawsOnBasePanels * 2 < draws.Length)
        {
            var derivedCells = new SectionCells(options);
            (Panel[] derived, long withoutLearnedItems) = Derive(derivedCells, draws, _items.LearnedLabCodes);
            if (derived.Length > 0)
            {
                (cells, panels, weighing, drawsWithoutLearnedItems, isDerived) = (derivedCells, derived, Weigh(derivedCells, derived, draws), withoutLearnedItems, true);
            }
        }

        var cellSupport = new CellSupport();
        var section = new JsonObject();
        var shrunk = new JsonObject();
        long undefinedCorrelations = 0;
        if (weighing.Total > 0)
        {
            // The weights are shares of the sampled draws of the kept panels.
            cellSupport.Add(CellSupport.PathOf(Section), weighing.Patients, weighing.Total);
            double?[] bounds = [.. _codeNames.Select(code => _faults.PlausibleBound(ResourceKind.LabObservation, code))];
            double[][]?[] matrices = new double[][]?[panels.Length];
            HashSet<string> taken = new(panels.Where(panel => panel.HasMatrix).SelectMany(panel => panel.Items), StringComparer.Ordinal);
            foreach (int p in Enumerable.Range(0, panels.Length).OrderBy(p => panels[p].HasMatrix ? 0 : 1))
            {
                Panel panel = panels[p];
                if (weighing.Kept[p] == 0 || panel.Items.Length < 2 || (!panel.HasMatrix && panel.Items.Any(taken.Contains)))
                {
                    continue;
                }

                if (Correlation(cells, panel, weighing.Draws[p], bounds, ref undefinedCorrelations) is { } learned)
                {
                    matrices[p] = learned.Matrix;
                    taken.UnionWith(panel.Items);
                    cellSupport.Add(CellSupport.PathOf(Section, panel.Name, "correlation"), learned.Patients, learned.Draws);
                    if (learned.Shrink > 0)
                    {
                        shrunk[panel.Name] = learned.Shrink;
                    }
                }
            }

            if (isDerived)
            {
                foreach ((string name, _, _) in _base)
                {
                    section[name] = null;
                }
            }

            for (int p = 0; p < panels.Length; p++)
            {
                var panel = new JsonObject();
                if (isDerived)
                {
                    panel["items"] = new JsonArray([.. panels[p].Items.Select(code => (JsonNode)code)]);
                }

                panel["weight"] = SectionCells.Round((double)weighing.Kept[p] / weighing.Total, SectionCells.ShareDecimals);
                if (matrices[p] is { } matrix)
                {
                    panel["correlation"] = new JsonArray([.. matrix.Select(row => (JsonNode)new JsonArray([.. row.Select(r => (JsonNode)r)]))]);
                }
                else if (isDerived)
                {
                    // A same-named base panel's matrix would not fit the derived items.
                    panel["correlation"] = null;
                }

                section[panels[p].Name] = panel;
            }

            modelOut[Section] = section;
        }

        _support.Write(modelOut, Section, cells.SuppressedCells);
        cellSupport.Write(modelOut, Section);
        JsonObject support = modelOut[SectionSupport.SupportProperty]![Section]!.AsObject();
        support["definitions"] = isDerived ? CorpusDefinitions : BaseDefinitions;
        support["sampleCapacity"] = _capacity;
        support[SampledDrawsProperty] = draws.Length;
        support["drawsOnBasePanels"] = drawsOnBasePanels;
        support["unassignedDraws"] = weighing.Unassigned;
        if (isDerived)
        {
            support["drawsWithoutLearnedItems"] = drawsWithoutLearnedItems;
        }

        support["uncodedRecords"] = _uncodedRecords;
        support["recordsWithoutValue"] = _recordsWithoutValue;
        support["recordsWithoutSpecimen"] = _recordsWithoutSpecimen;
        support["recordsOutsidePanels"] = _recordsOutsidePanels;
        support["repeatedCodes"] = draws.Sum(draw => (long)draw.Repeats);
        support["undefinedCorrelations"] = undefinedCorrelations;
        support["shrunk"] = shrunk;
    }

    private static double? Spearman(List<double> xs, List<double> ys)
    {
        if (xs.Count < 2)
        {
            return null;
        }

        double[] rx = MidRanks(xs);
        double[] ry = MidRanks(ys);
        double meanX = rx.Average();
        double meanY = ry.Average();
        double sxy = 0;
        double sxx = 0;
        double syy = 0;
        for (int i = 0; i < rx.Length; i++)
        {
            double dx = rx[i] - meanX;
            double dy = ry[i] - meanY;
            sxy += dx * dy;
            sxx += dx * dx;
            syy += dy * dy;
        }

        return sxx > 0 && syy > 0 ? Math.Clamp(sxy / Math.Sqrt(sxx * syy), -1, 1) : null;
    }

    // 1-based ranks, ties sharing their mean rank.
    private static double[] MidRanks(List<double> values)
    {
        double[] keys = [.. values];
        int[] order = [.. Enumerable.Range(0, keys.Length)];
        Array.Sort(keys, order);
        var ranks = new double[keys.Length];
        for (int first = 0; first < keys.Length;)
        {
            int end = first + 1;
            while (end < keys.Length && keys[end] == keys[first])
            {
                end++;
            }

            double rank = (first + 1 + end) / 2.0;
            for (int i = first; i < end; i++)
            {
                ranks[order[i]] = rank;
            }

            first = end;
        }

        return ranks;
    }

    // The Pearson correlation of two jointly standard normal scores whose Spearman correlation is rho.
    private static double NormalScoreCorrelation(double rho) => Math.Clamp(2 * Sine(Math.PI * rho / 6), -1, 1);

    // sin(x) for |x| <= π/6 by its Taylor series to x^13 (error below 1e-15 there), with IEEE operations in a fixed
    // order so it is bit-identical on every machine.
    private static double Sine(double x)
    {
        double square = x * x;
        double term = x;
        double sum = x;
        for (int n = 1; n <= 6; n++)
        {
            term *= -square / ((2 * n) * ((2 * n) + 1));
            sum += term;
        }

        return sum;
    }

    // The first of (1 - λ)·R + λ·I, λ = 0, 0.05, ..., 1, that is a valid correlation matrix after rounding, with its λ.
    private static (double[][] Matrix, double Shrink) PositiveDefinite(double[][] matrix)
    {
        int size = matrix.Length;
        for (int step = 0; step <= ShrinkSteps; step++)
        {
            double keep = (double)(ShrinkSteps - step) / ShrinkSteps;
            double[][] candidate = [.. matrix.Select((row, i) => row.Select((r, j) => i == j ? 1 : SectionCells.Round(r * keep, SectionCells.ShareDecimals)).ToArray())];
            if (CorrelationFactor.TryCreate(candidate, size, ModelPath.Root, []) is not null)
            {
                return (candidate, SectionCells.Round((double)step / ShrinkSteps, 2));
            }
        }

        throw new InvalidOperationException("The identity matrix is positive definite.");
    }

    // The panel sharing the most of the draw's codes, then missing the fewest items, then first in order (by name); -1
    // when no panel shares a code.
    private static int Assign(Draw draw, Panel[] panels)
    {
        int best = -1;
        int bestShared = 0;
        int bestMissing = int.MaxValue;
        for (int p = 0; p < panels.Length; p++)
        {
            int[] positions = panels[p].Positions;
            int shared = draw.Values.Count(entry => positions[entry.Code] >= 0);
            int missing = panels[p].Items.Length - shared;
            if (shared > bestShared || (shared > 0 && shared == bestShared && missing < bestMissing))
            {
                (best, bestShared, bestMissing) = (p, shared, missing);
            }
        }

        return best;
    }

    // Each draw assigned to its panel; a panel resting on too few patients is a suppressed cell whose draws are not kept.
    private static Weighing Weigh(SectionCells cells, Panel[] panels, Draw[] draws)
    {
        var assigned = new List<Draw>[panels.Length];
        for (int p = 0; p < panels.Length; p++)
        {
            assigned[p] = [];
        }

        long unassigned = 0;
        foreach (Draw draw in draws)
        {
            if (Assign(draw, panels) is var p and >= 0)
            {
                assigned[p].Add(draw);
            }
            else
            {
                unassigned++;
            }
        }

        var kept = new long[panels.Length];
        var keptPatients = new HashSet<ulong>();
        for (int p = 0; p < panels.Length; p++)
        {
            ulong[] patients = [.. assigned[p].Where(draw => draw.Patient is not null).Select(draw => draw.Patient!.Value).Distinct()];
            if (cells.Admit(patients.Length))
            {
                kept[p] = assigned[p].Count;
                keptPatients.UnionWith(patients);
            }
        }

        return new Weighing(assigned, kept, kept.Sum(), keptPatients.Count, unassigned);
    }

    private bool TryAdmit(ulong key)
    {
        if (_draws.Count == _capacity)
        {
            if (key > _largest.Peek())
            {
                return false;
            }

            _draws.Remove(_largest.Dequeue());
        }

        _largest.Enqueue(key, key);
        return true;
    }

    // The panels derived from the draws' code sets of learned lab codes, by descending draws, then code sequence; and the
    // draws with no learned lab code.
    private (Panel[] Panels, long WithoutLearnedItems) Derive(SectionCells cells, Draw[] draws, IReadOnlySet<string> learned)
    {
        Dictionary<string, CodeSet> sets = new(StringComparer.Ordinal);
        long withoutLearnedItems = 0;
        foreach (Draw draw in draws)
        {
            string[] codes = [.. draw.Values.Select(entry => _codeNames[entry.Code]).Where(learned.Contains).Order(StringComparer.Ordinal)];
            if (codes.Length == 0)
            {
                withoutLearnedItems++;
                continue;
            }

            string key = SetKey(codes);
            if (!sets.TryGetValue(key, out CodeSet? set))
            {
                set = new CodeSet(codes);
                sets.Add(key, set);
            }

            set.Draws++;
            if (draw.Patient is { } patient)
            {
                set.Patients.Add(patient);
            }
        }

        CodeSet[] kept =
        [
            .. sets.Values
                .Where(set => cells.Admit(set.Patients.Count))
                .OrderByDescending(set => set.Draws)
                .ThenBy(set => set.Codes, SequenceOrder),
        ];
        int digits = Math.Max(2, kept.Length.ToString(CultureInfo.InvariantCulture).Length);
        Panel[] panels =
        [
            .. kept.Select((set, rank) => new Panel(
                DerivedPrefix + (rank + 1).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0'),
                set.Codes,
                Positions(set.Codes),
                HasMatrix: false)),
        ];
        return (panels, withoutLearnedItems);
    }

    // An unambiguous key for a code sequence: each code prefixed by its length.
    private static string SetKey(string[] codes)
    {
        var key = new StringBuilder();
        foreach (string code in codes)
        {
            key.Append(code.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(code);
        }

        return key.ToString();
    }

    // The panel's learned matrix with the patients and draws of its thinnest pair, or null when a pair is suppressed or
    // undefined, so the base matrix (if any) stays.
    private (double[][] Matrix, double Shrink, int Patients, int Draws)? Correlation(SectionCells cells, Panel panel, List<Draw> draws, double?[] bounds, ref long undefined)
    {
        int size = panel.Items.Length;
        int[] positions = panel.Positions;
        double[][] matrix = [.. Enumerable.Range(0, size).Select(i => Enumerable.Range(0, size).Select(j => i == j ? 1.0 : 0.0).ToArray())];
        bool complete = true;
        double[] row = new double[size];
        List<double>[] xs = [.. Enumerable.Range(0, size * size).Select(_ => new List<double>())];
        HashSet<ulong>[] patients = [.. Enumerable.Range(0, size * size).Select(_ => new HashSet<ulong>())];
        List<(double Value, ulong? Patient)>[] measured = [.. Enumerable.Range(0, size).Select(_ => new List<(double, ulong?)>())];
        foreach (Draw draw in draws)
        {
            row.AsSpan().Fill(double.NaN);
            foreach ((int code, double value) in draw.Values)
            {
                if (positions[code] >= 0 && !(Math.Abs(value) > bounds[code]))
                {
                    row[positions[code]] = value;
                    measured[positions[code]].Add((value, draw.Patient));
                }
            }

            for (int i = 0; i < size; i++)
            {
                for (int j = i + 1; j < size; j++)
                {
                    if (!double.IsNaN(row[i]) && !double.IsNaN(row[j]))
                    {
                        // Pair (i, j) keeps its i values at [i * size + j] and its j values at [j * size + i].
                        xs[(i * size) + j].Add(row[i]);
                        xs[(j * size) + i].Add(row[j]);
                        if (draw.Patient is { } patient)
                        {
                            patients[(i * size) + j].Add(patient);
                        }
                    }
                }
            }
        }

        foreach (List<(double Value, ulong? Patient)> values in measured)
        {
            if (values.Count > 0 && cells.VariesInTooFew(values))
            {
                cells.Suppress();
                complete = false;
            }
        }

        for (int i = 0; i < size; i++)
        {
            for (int j = i + 1; j < size; j++)
            {
                if (!cells.Admit(patients[(i * size) + j].Count))
                {
                    complete = false;
                    continue;
                }

                if (Spearman(xs[(i * size) + j], xs[(j * size) + i]) is not { } rho)
                {
                    undefined++;
                    complete = false;
                    continue;
                }

                matrix[i][j] = matrix[j][i] = SectionCells.Round(NormalScoreCorrelation(rho), SectionCells.ShareDecimals);
            }
        }

        if (!complete)
        {
            return null;
        }

        (double[][] definite, double shrink) = PositiveDefinite(matrix);
        int thinnestPatients = int.MaxValue;
        int thinnestDraws = int.MaxValue;
        for (int i = 0; i < size; i++)
        {
            for (int j = i + 1; j < size; j++)
            {
                thinnestPatients = Math.Min(thinnestPatients, patients[(i * size) + j].Count);
                thinnestDraws = Math.Min(thinnestDraws, xs[(i * size) + j].Count);
            }
        }

        return (definite, shrink, thinnestPatients, thinnestDraws);
    }

    // Per sampled code index, the item's position in the panel, -1 for none; items never sampled have no index.
    private int[] Positions(string[] items)
    {
        var positions = new int[_codeNames.Count];
        positions.AsSpan().Fill(-1);
        for (int i = 0; i < items.Length; i++)
        {
            if (_codes.TryGetValue(items[i], out int code))
            {
                positions[code] = i;
            }
        }

        return positions;
    }

    // A panel being learned: its name, items in order, item positions by code index, and whether the base model gives it
    // a correlation matrix.
    private sealed record Panel(string Name, string[] Items, int[] Positions, bool HasMatrix);

    // The draws assigned to each panel, the draws kept per panel (0 for a suppressed one), their total and distinct
    // patients, and the draws assigned to no panel.
    private sealed record Weighing(List<Draw>[] Draws, long[] Kept, long Total, int Patients, long Unassigned);

    // One code set of the sampled draws: its codes in ordinal order, its draws and their distinct patients.
    private sealed class CodeSet(string[] codes)
    {
        public string[] Codes { get; } = codes;

        public long Draws { get; set; }

        public HashSet<ulong> Patients { get; } = [];
    }

    // One sampled draw: its codes' values and the lowest patient key of its observations.
    private sealed class Draw
    {
        public List<(int Code, double Value)> Values { get; } = [];

        public ulong? Patient { get; private set; }

        public int Repeats { get; private set; }

        public void Add(int code, double value, ulong? patient)
        {
            if (patient is { } key)
            {
                Patient = Patient is { } current ? Math.Min(current, key) : key;
            }

            for (int i = 0; i < Values.Count; i++)
            {
                if (Values[i].Code == code)
                {
                    Repeats++;
                    Values[i] = (code, Math.Min(Values[i].Value, value));
                    return;
                }
            }

            Values.Add((code, value));
        }
    }
}
