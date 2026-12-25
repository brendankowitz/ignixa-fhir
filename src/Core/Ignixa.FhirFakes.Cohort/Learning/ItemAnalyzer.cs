// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Learns the <c>items</c> section: the measured catalogs here (<c>lab</c>, <c>chart</c>, <c>output</c>,
/// <c>edTriage</c>, <c>edVitalSigns</c>, one per observation kind) and the coded catalogs through
/// <see cref="CatalogAnalyzer"/>, which this analyzer owns because the learner gives each section one analyzer.
/// Not thread-safe.
/// </summary>
/// <remarks>
/// <para>A measured item is keyed by the first coding of <c>code</c> with a code, and learned from records with a
/// numeric <c>valueQuantity.value</c> that is not a catalogued fault (<see cref="FhirQuantity.TryMeasurement"/>: a
/// sentinel is left out and float noise snapped back; others count in <c>support.items.recordsWithoutValue</c>, uncoded
/// ones in <c>uncodedRecords</c>). Each item is written whole or not at all, so the layer loads whatever it is merged
/// over: it needs at least <see cref="LearnOptions.MinPatientsPerCell"/> patients, a whitelisted display (the most
/// observed <c>coding.display</c> resting on that many patients) and a whitelisted unit (likewise, of the quantity's
/// known UCUM code, which a variant spelling of the text keeps, else its <c>unit</c> text) and a nameable system
/// (<see cref="CatalogAnalyzer.TryLearnedSystem"/>); otherwise it is one suppressed cell and nothing of it is written. A
/// written item has:
/// <list type="bullet">
/// <item><c>system</c>: the code's dominant system, when it is not the catalog's standard one (LOINC);</item>
/// <item><c>decimals</c>: the fewest decimals that write at least 99% of the values as observed (from the JSON number's
/// text; noisy values are not counted), so occasional over-precise values do not widen it, nor do those of fewer than
/// <see cref="LearnOptions.MinPatientsPerCell"/> patients;</item>
/// <item><c>values</c>: a quantile table (<see cref="SectionCells.QuantileTable"/>, knots rounded to two decimals past
/// <c>decimals</c>) of the item's values without its implausible readings (<see cref="FaultCensus.PlausibleBound"/>),
/// resting on the patients left with a plausible value (a lower bound, from the item's <see cref="PatientSample"/> and
/// its sketch); when they are too few the item is one suppressed cell. Faults are rates, never distribution components:
/// no mixture is learned for a spike, catalogued or not;</item>
/// <item><c>referenceLow</c>/<c>referenceHigh</c>: the first <c>referenceRange</c>'s bounds when every valued record
/// carrying a range carries the same pair (a range is the item's, while how many results carry it is a shape: a share of
/// chart rounds, say) and at least <see cref="LearnOptions.MinPatientsPerCell"/> patients do; explicitly <c>null</c> when
/// none carries a range (merged over a model, the layer removes its range); not written, and counted in
/// <c>inconsistentReferenceRanges</c>, otherwise.</item>
/// </list>
/// The shares of the item's whitelisted units are written to <c>support.items.units.&lt;catalog&gt;.&lt;code&gt;</c>
/// (the model holds one unit per item, the modal one), a variant spelling of the modal unit counted as it.</para>
/// <para>Memory: per item, a set of its distinct patients (one 64-bit key each, for <c>support.items.cells</c>), a
/// <see cref="QuantileSketch"/> (bounded), a <see cref="PatientSample"/> of
/// <c>32 * MinPatientsPerCell</c> patients, capped patient counters, and one entry per distinct display, system, unit
/// string and reference range seen. Every result depends only on the multiset of records the learner hands it.</para>
/// </remarks>
internal sealed class ItemAnalyzer : IModelSectionAnalyzer
{
    private const double DecimalsCoverage = 0.99;
    private const int ExtraKnotDecimals = 2;
    private const int MaxKnotDecimals = 15;

    // Measured catalogs in ItemsSection.MeasuredCatalogs order, with the kind each is learned from.
    private static readonly IReadOnlyList<(string Name, ResourceKind Kind)> Measured = ItemsSection.MeasuredCatalogKinds;

    // Indexed by kind: the index in Measured of the catalog it carries, -1 for none.
    private static readonly int[] CatalogOfKind = BuildCatalogOfKind();

    private readonly int _minPatients;
    private readonly FaultCensus _faults;
    private readonly SectionSupport _support = new();
    private readonly CatalogAnalyzer _catalogs;
    private readonly Dictionary<string, ItemTally>[] _items = [.. Measured.Select(_ => new Dictionary<string, ItemTally>(StringComparer.Ordinal))];
    private HashSet<string>? _learnedLabCodes;
    private HashSet<string>? _learnedDrugCodes;
    private long _uncodedRecords;
    private long _recordsWithoutValue;

    /// <summary>
    /// Creates the analyzer for the learner's hygiene policy, which its per-item tallies are sized by, reading implausible
    /// readings from the learner's <paramref name="faults"/>, and looking for a verified model's <paramref name="compounds"/>.
    /// </summary>
    public ItemAnalyzer(LearnOptions options, FaultCensus faults, IReadOnlyDictionary<string, CompoundSpec>? compounds = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(faults);
        _minPatients = options.MinPatientsPerCell;
        _faults = faults;
        _catalogs = new CatalogAnalyzer(options, faults.LocalCodeSystem, compounds);
    }

    public string Section => "items";

    /// <summary>The measured catalogs in <see cref="ItemsSection"/> order, each with the kind it is learned from.</summary>
    internal static IReadOnlyList<(string Name, ResourceKind Kind)> MeasuredCatalogs => Measured;

    /// <summary>
    /// The codes this analyzer wrote to <c>items.lab</c>: the lab items a learned panel may list (<see cref="PanelAnalyzer"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">The analyzer has not completed.</exception>
    public IReadOnlySet<string> LearnedLabCodes =>
        _learnedLabCodes ?? throw new InvalidOperationException("The items analyzer has not completed; it must complete before an analyzer reads its lab codes.");

    /// <summary>
    /// The codes this analyzer wrote to <c>items.drug</c>, replacing the base model's formulary; null when it learned none, so
    /// the base model's stays (<see cref="ChainAnalyzer"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">The analyzer has not completed.</exception>
    public IReadOnlySet<string>? LearnedDrugCodes =>
        _learnedLabCodes is null ? throw new InvalidOperationException("The items analyzer has not completed; it must complete before an analyzer reads its drug codes.") : _learnedDrugCodes;

    public void Observe(ResourceKind kind, JsonElement resource)
    {
        int catalog = CatalogOfKind[(int)kind];
        if (catalog < 0)
        {
            if (_catalogs.Observe(kind, resource))
            {
                _support.Count(resource);
            }

            return;
        }

        _support.Count(resource);
        if (!FhirCoding.TryFirst(resource, "code", out string code, out string? display, out string system))
        {
            _uncodedRecords++;
            return;
        }

        if (!FhirQuantity.TryMeasurement(resource, out JsonElement quantity, out double number, out bool noisy))
        {
            _recordsWithoutValue++;
            return;
        }

        if (!_items[catalog].TryGetValue(code, out ItemTally? item))
        {
            item = new ItemTally(_minPatients);
            _items[catalog].Add(code, item);
        }

        ulong? patient = PatientKeys.TryGet(resource, out ulong key) ? key : null;
        int? decimals = noisy ? null : DecimalsOf(JsonMarshal.GetRawUtf8Value(quantity.GetProperty("value")));
        FhirQuantity.TryUnit(quantity, referenceRange: default, out string? unitText, out string? unitCode);
        string? tallied = string.Equals(system, _faults.LocalCodeSystem, StringComparison.Ordinal) ? null : system;
        item.Observe(number, decimals, display, tallied, FhirQuantity.UnitKey(unitText, unitCode), ReferenceRangeOf(resource), patient);
    }

    public void Complete(JsonObject modelOut, LearnOptions options)
    {
        if (options.MinPatientsPerCell != _minPatients)
        {
            throw new InvalidOperationException("The items analyzer was created for a different MinPatientsPerCell than it is completed with.");
        }

        var cells = new SectionCells(options);
        var cellSupport = new CellSupport();
        var section = new JsonObject();
        var units = new JsonObject();
        long inconsistentRanges = 0;
        for (int i = 0; i < Measured.Count; i++)
        {
            var catalog = new JsonObject();
            var catalogUnits = new JsonObject();
            foreach ((string code, ItemTally tally) in _items[i])
            {
                if (Item(cells, Measured[i], code, tally, ref inconsistentRanges) is not { } learned)
                {
                    continue;
                }

                catalog[code] = learned.Item;
                cellSupport.Add(CellSupport.PathOf(Section, Measured[i].Name, code, "values"), tally.DistinctPatients.Count, learned.Values);
                catalogUnits[code] = UnitShares(tally, (string)learned.Item["unit"]!);
            }

            if (catalog.Count > 0)
            {
                section[Measured[i].Name] = catalog;
                units[Measured[i].Name] = catalogUnits;
            }

            if (Measured[i].Kind == ResourceKind.LabObservation)
            {
                _learnedLabCodes = new HashSet<string>(catalog.Select(entry => entry.Key), StringComparer.Ordinal);
            }
        }

        var support = new JsonObject();
        _catalogs.Complete(section, cells, cellSupport, support);
        _learnedDrugCodes = section["drug"] is JsonObject drugs ? new HashSet<string>(drugs.Select(entry => entry.Key), StringComparer.Ordinal) : null;
        if (section.Count > 0)
        {
            modelOut[Section] = section;
        }

        _support.Write(modelOut, Section, cells.SuppressedCells);
        cellSupport.Write(modelOut, Section);
        JsonObject itemsSupport = modelOut[SectionSupport.SupportProperty]![Section]!.AsObject();
        itemsSupport["units"] = units;
        itemsSupport["uncodedRecords"] = _uncodedRecords + _catalogs.UncodedRecords;
        itemsSupport["recordsWithoutValue"] = _recordsWithoutValue;
        itemsSupport["inconsistentReferenceRanges"] = inconsistentRanges;
        foreach ((string name, JsonNode? value) in support.ToArray())
        {
            support.Remove(name);
            itemsSupport[name] = value;
        }
    }

    private static int[] BuildCatalogOfKind()
    {
        int[] catalogs = [.. Enumerable.Repeat(-1, ResourceKinds.All.Count)];
        for (int i = 0; i < Measured.Count; i++)
        {
            catalogs[(int)Measured[i].Kind] = i;
        }

        return catalogs;
    }

    // The digits a JSON number's UTF-8 text writes after the decimal point, net of its exponent, within ScaledDecimal's
    // scales. The text is a valid JSON number, so its exponent is digits after an optional sign.
    private static int DecimalsOf(ReadOnlySpan<byte> number)
    {
        int exponentAt = number.IndexOfAny((byte)'e', (byte)'E');
        ReadOnlySpan<byte> mantissa = exponentAt < 0 ? number : number[..exponentAt];
        int point = mantissa.IndexOf((byte)'.');
        long decimals = point < 0 ? 0 : mantissa.Length - point - 1;
        if (exponentAt >= 0)
        {
            ReadOnlySpan<byte> exponent = number[(exponentAt + 1)..];
            bool negative = exponent[0] == (byte)'-';
            long magnitude = 0;
            foreach (byte digit in exponent[(exponent[0] is (byte)'-' or (byte)'+' ? 1 : 0)..])
            {
                magnitude = Math.Min((magnitude * 10) + (digit - '0'), int.MaxValue);
            }

            decimals += negative ? magnitude : -magnitude;
        }

        return (int)Math.Clamp(decimals, 0, ScaledDecimal.MaxScale);
    }

    // The first referenceRange's numeric low and high values; null when the resource has no range.
    private static (double? Low, double? High)? ReferenceRangeOf(JsonElement resource)
    {
        if (!resource.TryGetProperty("referenceRange", out JsonElement ranges) || ranges.ValueKind != JsonValueKind.Array
            || ranges.GetArrayLength() == 0 || ranges[0].ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return (Bound(ranges[0], "low"), Bound(ranges[0], "high"));

        static double? Bound(JsonElement range, string property) =>
            range.TryGetProperty(property, out JsonElement quantity) && quantity.ValueKind == JsonValueKind.Object
            && quantity.TryGetProperty("value", out JsonElement value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out double number) && double.IsFinite(number)
                ? number
                : null;
    }

    // The item and the values its table rests on, or null when it is suppressed.
    private (JsonObject Item, long Values)? Item(SectionCells cells, (string Name, ResourceKind Kind) catalog, string code, ItemTally tally, ref long inconsistentRanges)
    {
        ResourceKind kind = catalog.Kind;
        int patients = tally.Patients.Count;
        if (!cells.Admit(patients))
        {
            return null;
        }

        if (!ModelValidator.IsCode(code) || !tally.Displays.TryBest(out string? display, ModelValidator.IsText) || !tally.Units.TryBest(out string? unit, ModelValidator.IsCode)
            || !CatalogAnalyzer.TryLearnedSystem(tally.Systems, CatalogSystems.StandardOf(catalog.Name), out string? system))
        {
            cells.Suppress();
            return null;
        }

        // Implausible readings are a fault, counted by the census: the table holds the plausible values alone, resting on
        // the patients certainly holding one (the sample's or the sketch's count, whichever certifies more; both are
        // lower bounds). The caller admitted the item's patients, so a table over all its values is never suppressed.
        QuantileSketch values = tally.Values;
        int valuePatients = patients;
        if (_faults.PlausibleBound(kind, code) is { } bound)
        {
            values = values.WithinMagnitude(bound);
            valuePatients = Math.Max(tally.Patients.CountWithMagnitudeWithin(bound), values.DistinctPatients);
        }

        bool rangeConsistent = tally.TryReferenceRange(out double? low, out double? high);

        // A value is written as a scaled 64-bit integer, so the decimals must also write the table's ends, the range and
        // the ImplausibleValue reading; each fewer decimals rounds the knots coarser, so the table is rebuilt until they do.
        int decimals = tally.Decimals();
        JsonObject? table;
        while (true)
        {
            table = cells.QuantileTable(values, valuePatients, Math.Min(decimals + ExtraKnotDecimals, MaxKnotDecimals));
            if (table is null)
            {
                return null;
            }

            JsonArray knots = table["knots"]!.AsArray();
            int representable = RepresentableDecimals(decimals, (double)knots[0]!, (double)knots[^1]!, rangeConsistent ? low : null, rangeConsistent ? high : null);
            if (representable < 0)
            {
                cells.Suppress();
                return null;
            }

            if (representable == decimals)
            {
                break;
            }

            decimals = representable;
        }

        var item = new JsonObject { ["display"] = display };
        if (system is not null)
        {
            item["system"] = system;
        }

        item["unit"] = unit;
        item["decimals"] = decimals;
        item["values"] = table;

        if (rangeConsistent)
        {
            item["referenceLow"] = low;
            item["referenceHigh"] = high;
        }
        else
        {
            inconsistentRanges++;
        }

        return (item, values.Count);
    }

    // The most decimals, at most the observed, that write the item's lowest and highest value, its reference bounds and
    // the reading ImplausibleValue writes for it (model validation rejects an item that cannot, when the fault is rated);
    // -1 when even whole numbers cannot.
    private static int RepresentableDecimals(int observed, double lowest, double highest, double? referenceLow, double? referenceHigh)
    {
        double reading = ImplausibleReading.Of(lowest, highest);
        for (int decimals = observed; decimals >= 0; decimals--)
        {
            byte scale = (byte)decimals;
            if (Fits(reading) && Fits(lowest) && Fits(highest) && Fits(referenceLow) && Fits(referenceHigh))
            {
                return decimals;
            }

            bool Fits(double? value) => value is not { } number || ScaledDecimal.TryRound(number, scale, out _);
        }

        return -1;
    }

    // The shares of the item's whitelisted units, a variant spelling of its unit (only text without a UCUM code can be
    // one; a code is the unit itself) counted as the unit.
    private static JsonObject UnitShares(ItemTally tally, string unit)
    {
        SortedDictionary<string, double> shares = tally.Units.Shares(SectionCells.ShareDecimals);
        var folded = new JsonObject();
        foreach ((string text, double share) in shares)
        {
            string key = UnitVariants.IsVariantOf(text, unit) ? unit : text;
            folded[key] = SectionCells.Round(((double?)folded[key] ?? 0) + share, SectionCells.ShareDecimals);
        }

        return folded;
    }

    // One measured item's accumulated observations.
    private sealed class ItemTally(int minPatients)
    {
        // Per number of decimals, the values written with that many and their capped patients.
        private readonly (long Values, PatientCounter? Patients)[] _decimals = new (long, PatientCounter?)[ScaledDecimal.MaxScale + 1];
        private readonly Dictionary<(double? Low, double? High), PatientCounter> _ranges = [];

        public QuantileSketch Values { get; } = new(QuantileSketch.DefaultCapacity, minPatients);

        // Sized where the knot count saturates: min(KnotCount, patients / threshold + 1) is exact below it.
        public PatientSample Patients { get; } = new((SectionCells.KnotCount - 1) * minPatients);

        // Every distinct patient, for the cell's support; the capped sample above serves suppression and knots.
        public HashSet<ulong> DistinctPatients { get; } = [];

        public TextTally<string> Displays { get; } = new(minPatients, StringComparer.Ordinal);

        public TextTally<string> Units { get; } = new(minPatients, StringComparer.Ordinal);

        // The code's systems (the empty string for a coding without one); the local code system is never tallied.
        public TextTally<string> Systems { get; } = new(minPatients, StringComparer.Ordinal);

        public void Observe(double value, int? decimals, string? display, string? system, string? unit, (double? Low, double? High)? range, ulong? patient)
        {
            if (patient is { } key)
            {
                Values.Add(value, key);
                Patients.Add(key, value);
                DistinctPatients.Add(key);
            }
            else
            {
                Values.Add(value);
            }

            if (decimals is { } written)
            {
                PatientCounter writers = _decimals[written].Patients ?? new PatientCounter(minPatients);
                Count(writers, patient);
                _decimals[written] = (_decimals[written].Values + 1, writers);
            }

            if (display is not null)
            {
                Displays.Add(display, patient);
            }

            if (system is not null)
            {
                Systems.Add(system, patient);
            }

            if (unit is { Length: > 0 })
            {
                Units.Add(unit, patient);
            }

            if (range is { } pair)
            {
                if (!_ranges.TryGetValue(pair, out PatientCounter? carriers))
                {
                    carriers = new PatientCounter(minPatients);
                    _ranges.Add(pair, carriers);
                }

                Count(carriers, patient);
            }

            static void Count(PatientCounter counter, ulong? patient)
            {
                if (patient is { } key)
                {
                    counter.Add(key);
                }
            }
        }

        // The fewest decimals covering DecimalsCoverage of the values, or all but those of too few patients.
        public int Decimals()
        {
            long total = _decimals.Sum(written => written.Values);
            long beyond = 0;
            var writers = new PatientCounter(minPatients);
            for (int d = _decimals.Length - 1; d > 0; d--)
            {
                beyond += _decimals[d].Values;
                if (_decimals[d].Patients is { } patients)
                {
                    writers.UnionWith(patients);
                }

                if (total - beyond < total * DecimalsCoverage && writers.Count == writers.Cap)
                {
                    return d;
                }
            }

            return 0;
        }

        // The range every value carrying one carries (both bounds null when none does); false when ranges disagree, the one
        // range is of too few patients or it is upside down.
        public bool TryReferenceRange(out double? low, out double? high)
        {
            low = null;
            high = null;
            if (_ranges.Count == 0)
            {
                return true;
            }

            if (_ranges.Count > 1)
            {
                return false;
            }

            ((low, high), PatientCounter carriers) = _ranges.Single();
            return carriers.Count == carriers.Cap && !(low > high);
        }
    }
}
