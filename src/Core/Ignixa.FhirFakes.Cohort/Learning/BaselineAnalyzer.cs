// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Learns the <c>baselines</c> section: per measured item code, <c>betweenPatientShare</c> (the share of its normal
/// score's variance that is the patient's own) and <c>lag1</c> (the AR(1) coefficient of the rest between consecutive
/// measurements within a stay, in time order), the two parameters of <see cref="Model.BaselineSpec"/>. Not thread-safe.
/// </summary>
/// <remarks>
/// <para>Measurements: a record of a measured kind (<see cref="ItemAnalyzer.MeasuredCatalogs"/>) with a coded
/// <c>code</c>, a numeric <c>valueQuantity.value</c> that is not a catalogued fault (a sentinel is left out, float noise
/// snapped back and an implausible reading, <see cref="FaultCensus.PlausibleBound"/>, dropped when estimating), a patient, an <c>encounter</c> reference and an
/// <c>effectiveDateTime</c> with a time; others count in <c>support.baselines</c> (<c>uncodedRecords</c>,
/// <c>recordsWithoutValue</c>, <c>recordsWithoutPatient</c>, <c>recordsWithoutEncounter</c>, <c>untimedRecords</c>).
/// A stay is the encounter the measurements reference, as the engine chains them: the hospital stay for labs, the ICU
/// stay or ED visit for charting. Within a stay, measurements are in time order, ties by value.</para>
/// <para>Estimator: values become normal scores z (Φ⁻¹ of their mid-rank among the item's values, standardized). Under the
/// model <c>z = √s·b + √(1 − s)·e</c>, with b the patient's baseline and e a stationary AR(1) chain of coefficient φ
/// restarted in each stay, the lag-k correlation within a stay is <c>s + (1 − s)·φ^k</c> and two stays of one patient share
/// only b. φ comes first, from within-patient demeaned scores: subtracting the patient's mean removes b exactly, so the
/// pooled ratio of consecutive within-stay products to squares estimates the chain alone, free of s, and is matched to
/// its exact expectation under demeaning (<see cref="DemeanedLag"/>) instead of being corrected to first order. An
/// estimate that first fixed s and then read φ off the lag-1 level <c>s + (1 − s)·φ</c> would multiply every error by
/// 1/(1 − s). Then s, given φ, is the weighted least-squares fit of three moments, each averaged with one weight per stay
/// or patient (every product within a patient shares its b², so pooling products would let a few long stays decide): the
/// lag-1 level <c>R₁ = s + (1 − s)·φ</c> (mean of each stay's lag-1 correlation); the contrasts
/// <c>D_k = r₁ − r_k = (1 − s)·(φ − φ^k)</c> for k = 2…32 within each stay long enough, which cancel the stay's b²
/// exactly; and the across-stay product of stay means <c>C = s</c> (an intraclass correlation free of the chain). A patient
/// of three measurements with a within-stay pair is needed to tell φ from s, so an item without enough such patients is
/// not written (see Hygiene). s is kept in [0, 0.99]
/// and φ in [−0.99, 0.99]; both are rounded to <see cref="SectionCells.ShareDecimals"/>.</para>
/// <para>Hygiene: an item is one cell resting on its sampled patients that inform its lag-1 estimate: three or more
/// measurements with two in one stay (a patient of two has a demeaned pair that says nothing about φ, so counting it would
/// let a cell pass the threshold on patients its estimate does not rest on). An item whose values differ from their most
/// common one in some patients but too few is suppressed too (<see cref="SectionCells.VariesInTooFew"/>), and items whose
/// values do not vary count in <c>constantItems</c>. The model keys baselines by code alone, so a code measured in several
/// catalogs is learned from the first, in catalog order, that writes it (<c>sharedCodes</c> counts the others).</para>
/// <para>Memory: per item, the measurements of the patients with the smallest keys (<see cref="PatientKeys"/> hashes)
/// whose measurements fit <see cref="DefaultValueBudget"/> (or the given budget), about 24 bytes each. A patient is
/// evicted whole once the budget is exceeded, and later measurements of evicted or larger keys are refused, so the sample
/// is exactly the patients below a key threshold with all their measurements: a function of the multiset of records.</para>
/// </remarks>
internal sealed class BaselineAnalyzer : IModelSectionAnalyzer
{
    /// <summary>The measurements sampled per item by default.</summary>
    public const int DefaultValueBudget = 1 << 15;

    /// <summary>
    /// The <c>support.baselines</c> property holding, per written item whose lag-1 its pairs identify, the standard error of
    /// <c>lag1</c> and what that error moves <c>betweenPatientShare</c> by, under those names.
    /// </summary>
    public const string ErrorsProperty = "errors";

    /// <summary>The share's name in a baseline and its errors.</summary>
    public const string ShareProperty = "betweenPatientShare";

    /// <summary>The lag-1 coefficient's name in a baseline and its errors.</summary>
    public const string Lag1Property = "lag1";

    private const string EncounterType = "Encounter";
    private const double MaxShare = 0.99;
    private const double MaxLag = 0.99;
    private const double LagStep = 0.01;
    private const int BisectionSteps = 40;
    private const int MaxLagFitted = 32;
    private const double MinProbability = 1.0 / 9007199254740992.0;

    // Indexed by kind: the index in ItemAnalyzer.MeasuredCatalogs of the catalog it carries, -1 for none.
    private static readonly int[] CatalogOfKind = BuildCatalogOfKind();

    private readonly int _budget;
    private readonly FaultCensus _faults;
    private readonly SectionSupport _support = new();
    private readonly Dictionary<string, ItemSample>[] _items = [.. ItemAnalyzer.MeasuredCatalogs.Select(_ => new Dictionary<string, ItemSample>(StringComparer.Ordinal))];
    private long _uncodedRecords;
    private long _recordsWithoutValue;
    private long _recordsWithoutPatient;
    private long _recordsWithoutEncounter;
    private long _untimedRecords;

    /// <param name="faults">The learner's fault census, which knows each item's implausible readings once every record is seen.</param>
    /// <param name="valueBudget">The most measurements sampled per item; at least 1.</param>
    public BaselineAnalyzer(FaultCensus faults, int valueBudget = DefaultValueBudget)
    {
        ArgumentNullException.ThrowIfNull(faults);
        ArgumentOutOfRangeException.ThrowIfLessThan(valueBudget, 1);
        _faults = faults;
        _budget = valueBudget;
    }

    public string Section => "baselines";

    public void Observe(ResourceKind kind, JsonElement resource)
    {
        int catalog = CatalogOfKind[(int)kind];
        if (catalog < 0)
        {
            return;
        }

        _support.Count(resource);
        if (!FhirCoding.TryFirst(resource, "code", out string code, out _))
        {
            _uncodedRecords++;
        }
        else if (!FhirQuantity.TryMeasurement(resource, out _, out double value, out _))
        {
            _recordsWithoutValue++;
        }
        else if (!PatientKeys.TryGet(resource, out ulong patient))
        {
            _recordsWithoutPatient++;
        }
        else if (FhirReference.IdOf(resource, "encounter", EncounterType) is not { Length: > 0 } encounter)
        {
            _recordsWithoutEncounter++;
        }
        else if (EffectiveEpoch(resource) is not { } time)
        {
            _untimedRecords++;
        }
        else
        {
            if (!_items[catalog].TryGetValue(code, out ItemSample? sample))
            {
                sample = new ItemSample(_budget);
                _items[catalog].Add(code, sample);
            }

            sample.Add(patient, new Measurement(StayCensus.EncounterKey(encounter), time, value));
        }
    }

    public void Complete(JsonObject modelOut, LearnOptions options)
    {
        var cells = new SectionCells(options);
        var cellSupport = new CellSupport();
        var section = new JsonObject();
        var errors = new JsonObject();
        long constantItems = 0;
        long sharedCodes = 0;
        for (int catalog = 0; catalog < _items.Length; catalog++)
        {
            ResourceKind kind = ItemAnalyzer.MeasuredCatalogs[catalog].Kind;
            foreach ((string code, ItemSample sample) in _items[catalog].OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                if (section.ContainsKey(code))
                {
                    sharedCodes++;
                    continue;
                }

                if (Estimate(cells, sample, _faults.PlausibleBound(kind, code), ref constantItems) is { } baseline)
                {
                    section[code] = new JsonObject
                    {
                        [ShareProperty] = SectionCells.Round(baseline.Share, SectionCells.ShareDecimals),
                        [Lag1Property] = SectionCells.Round(baseline.Lag1, SectionCells.ShareDecimals),
                    };

                    // The estimate rests on the item's sample: its patients with lags and their measurements.
                    cellSupport.Add(CellSupport.PathOf(Section, code), baseline.Patients, baseline.Measurements);
                    if (baseline.Errors is { } error)
                    {
                        errors[code] = new JsonObject
                        {
                            [ShareProperty] = SectionCells.Round(error.Share, SectionCells.ShareDecimals),
                            [Lag1Property] = SectionCells.Round(error.Lag1, SectionCells.ShareDecimals),
                        };
                    }
                }
            }
        }

        if (section.Count > 0)
        {
            modelOut[Section] = section;
        }

        _support.Write(modelOut, Section, cells.SuppressedCells);
        cellSupport.Write(modelOut, Section);
        JsonObject support = modelOut[SectionSupport.SupportProperty]![Section]!.AsObject();
        support[ErrorsProperty] = errors;
        support["valueBudget"] = _budget;
        support["uncodedRecords"] = _uncodedRecords;
        support["recordsWithoutValue"] = _recordsWithoutValue;
        support["recordsWithoutPatient"] = _recordsWithoutPatient;
        support["recordsWithoutEncounter"] = _recordsWithoutEncounter;
        support["untimedRecords"] = _untimedRecords;
        support["constantItems"] = constantItems;
        support["sharedCodes"] = sharedCodes;
    }

    private static int[] BuildCatalogOfKind()
    {
        int[] catalogs = [.. Enumerable.Repeat(-1, ResourceKinds.All.Count)];
        for (int i = 0; i < ItemAnalyzer.MeasuredCatalogs.Count; i++)
        {
            catalogs[(int)ItemAnalyzer.MeasuredCatalogs[i].Kind] = i;
        }

        return catalogs;
    }

    private static long? EffectiveEpoch(JsonElement resource) =>
        FhirReference.StringProperty(resource, "effectiveDateTime") is { } text && FhirDateTime.TryParse(text, out FhirDateTime value)
            ? value.EpochSeconds
            : null;

    // The item's (s, φ) with the standard error of φ and the change of s it makes (null when φ is not identified) and the
    // sampled patients and measurements it rests on, or null when it rests on too few patients (a suppressed cell) or does
    // not vary.
    private static (double Share, double Lag1, (double Share, double Lag1)? Errors, int Patients, int Measurements)? Estimate(SectionCells cells, ItemSample sample, double? plausibleBound, ref long constantItems)
    {
        // Every plausible measurement in stay order: patients by key, then stays by key, then time and value. Implausible
        // readings are a fault the census counts, not values of the item.
        KeyValuePair<ulong, List<Measurement>>[] patients =
        [
            .. sample.Patients
                .Select(patient => plausibleBound is { } bound ? KeyValuePair.Create(patient.Key, patient.Value.FindAll(m => Math.Abs(m.Value) <= bound)) : patient)
                .Where(patient => patient.Value.Count > 0)
                .OrderBy(patient => patient.Key),
        ];
        Measurement[] measurements = [.. patients.SelectMany(patient => patient.Value.OrderBy(m => m.Stay).ThenBy(m => m.Time).ThenBy(m => m.Value))];
        if (NormalScores(measurements) is not { } scores)
        {
            constantItems++;
            return null;
        }

        if (cells.VariesInTooFew([.. patients.SelectMany(patient => patient.Value.Select(m => (m.Value, (ulong?)patient.Key)))]))
        {
            cells.Suppress();
            return null;
        }

        // Per stay: its lag-1 correlation r₁ (the level) and, at each longer lag k, the contrast r₁ − r_k; per patient with
        // two or more stays: the mean product of its stay means. Each is averaged with one weight per stay or patient,
        // because every product within a patient shares its baseline, so pooling products would let a few long stays and
        // their patients' baselines dominate. Within a stay the contrast cancels the baseline exactly.
        double level = 0;
        long levelStays = 0;
        var contrasts = new double[MaxLagFitted + 1];
        var contrastStays = new long[MaxLagFitted + 1];
        double across = 0;
        long acrossPatients = 0;
        int patientsWithLags = 0;
        List<double> stayMeans = [];
        List<int> stayLengths = [];
        var demeaned = new DemeanedLag();
        var lags = new double[MaxLagFitted + 1];
        int offset = 0;
        foreach ((_, List<Measurement> values) in patients)
        {
            int patientEnd = offset + values.Count;
            bool hasLag = false;
            stayMeans.Clear();
            stayLengths.Clear();
            for (int first = offset; first < patientEnd;)
            {
                int end = first + 1;
                while (end < patientEnd && measurements[end].Stay == measurements[first].Stay)
                {
                    end++;
                }

                int length = end - first;
                stayLengths.Add(length);
                double total = 0;
                for (int t = first; t < end; t++)
                {
                    total += scores[t];
                }

                stayMeans.Add(total / length);
                int maxLag = Math.Min(MaxLagFitted, length - 1);
                for (int k = 1; k <= maxLag; k++)
                {
                    double products = 0;
                    for (int t = first; t + k < end; t++)
                    {
                        products += scores[t] * scores[t + k];
                    }

                    lags[k] = products / (length - k);
                }

                if (maxLag >= 1)
                {
                    hasLag = true;
                    level += lags[1];
                    levelStays++;
                    for (int k = 2; k <= maxLag; k++)
                    {
                        contrasts[k] += lags[1] - lags[k];
                        contrastStays[k]++;
                    }
                }

                first = end;
            }

            if (hasLag)
            {
                demeaned.Add(scores.AsSpan(offset, values.Count), stayLengths);

                // A patient of two values has a demeaned pair that is always −½ of its squares: nothing about φ.
                if (values.Count >= 3)
                {
                    patientsWithLags++;
                }
            }

            if (stayMeans.Count >= 2)
            {
                double products = 0;
                for (int a = 0; a < stayMeans.Count; a++)
                {
                    for (int b = a + 1; b < stayMeans.Count; b++)
                    {
                        products += stayMeans[a] * stayMeans[b];
                    }
                }

                across += products / (stayMeans.Count * (stayMeans.Count - 1) / 2);
                acrossPatients++;
            }

            offset = patientEnd;
        }

        if (!cells.Admit(patientsWithLags))
        {
            return null;
        }

        (int Lag, double Contrast, double Stays)[] observedContrasts =
        [
            .. Enumerable.Range(2, MaxLagFitted - 1).Where(k => contrastStays[k] > 0).Select(k => (k, contrasts[k] / contrastStays[k], (double)contrastStays[k])),
        ];
        double lag1 = demeaned.Lag1();
        double share = Share(lag1);
        double error = demeaned.StandardError(lag1);

        // s is read off moments given φ, so φ's error is s's too: near φ = 1 the lag-1 level s + (1 − s)·φ hardly tells them apart.
        (double, double)? errors = double.IsFinite(error)
            ? (Math.Abs(Share(Math.Max(lag1 - error, -MaxLag)) - Share(Math.Min(lag1 + error, MaxLag))) / 2, error)
            : null;
        return (share, lag1, errors, patientsWithLags, measurements.Length);

        double Share(double phi) =>
            ShareAt(phi, (level / levelStays, levelStays), observedContrasts, acrossPatients > 0 ? (across / acrossPatients, acrossPatients) : (0, 0));
    }

    // The s that best fits, by weighted least squares, three kinds of moment that are linear in s once φ is known: the
    // lag-1 level R₁ = s + (1 − s)·φ, the contrasts D_k = (1 − s)·(φ − φ^k), and the across-stay product C = s (weight 0
    // without patients of two stays). Each moment is y = s·x + noise with weight w (its stays or patients), so
    // s = Σwxy / Σwx², kept in [0, MaxShare].
    private static double ShareAt(
        double phi,
        (double Value, double Weight) level,
        (int Lag, double Contrast, double Stays)[] contrasts,
        (double Value, double Weight) acrossStays)
    {
        double sxy = 0;
        double sxx = 0;
        Accumulate(1 - phi, level.Value - phi, level.Weight);
        foreach ((int lag, double contrast, double stays) in contrasts)
        {
            double gap = phi - Power(phi, lag);
            Accumulate(-gap, contrast - gap, stays);
        }

        Accumulate(1, acrossStays.Value, acrossStays.Weight);
        return sxx > 0 ? Math.Clamp(sxy / sxx, 0, MaxShare) : 0;

        void Accumulate(double x, double y, double weight)
        {
            sxy += weight * x * y;
            sxx += weight * x * x;
        }
    }

    // x^n by squaring, for n ≥ 0.
    internal static double Power(double x, int n)
    {
        double result = 1;
        for (double square = x; n > 0; n >>= 1, square *= square)
        {
            if ((n & 1) == 1)
            {
                result *= square;
            }
        }

        return result;
    }

    // Φ⁻¹ of each value's mid-rank among all values, standardized to mean 0 and variance 1; null when the values do not vary.
    private static double[]? NormalScores(Measurement[] measurements)
    {
        int count = measurements.Length;
        double[] keys = [.. measurements.Select(m => m.Value)];
        int[] order = [.. Enumerable.Range(0, count)];
        Array.Sort(keys, order);
        var scores = new double[count];
        for (int first = 0; first < count;)
        {
            int end = first + 1;
            while (end < count && keys[end] == keys[first])
            {
                end++;
            }

            // The mid-rank (first + 1 + end) / 2 as a probability (rank − 1/2) / count.
            double probability = Math.Clamp((first + end) / (2.0 * count), MinProbability, 1 - MinProbability);
            double score = DeterministicMath.NormalQuantile(probability);
            for (int i = first; i < end; i++)
            {
                scores[order[i]] = score;
            }

            first = end;
        }

        double mean = scores.Average();
        double variance = scores.Sum(score => (score - mean) * (score - mean)) / count;
        if (!(variance > 0))
        {
            return null;
        }

        double sd = Math.Sqrt(variance);
        for (int i = 0; i < count; i++)
        {
            scores[i] = (scores[i] - mean) / sd;
        }

        return scores;
    }

    // One measurement: the stay (encounter key), its effective instant in epoch seconds and its value.
    private readonly record struct Measurement(ulong Stay, long Time, double Value);

    // The lag-1 estimator from within-patient demeaned pairs. For a patient of N measurements over stays of n_j each,
    // u = z − z̄ (the patient's mean) removes its baseline b exactly, leaving √(1 − s)·(e − ē). Pooled over patients,
    // A = Σ u_t·u_{t+1} (consecutive pairs within a stay) and B = Σ u_t² both carry the factor (1 − s), so their ratio does
    // not depend on s. Demeaning biases the ratio below φ (the classic small-sample bias, about −(1 + 3φ)/N for one
    // series), so rather than an approximate correction the ratio is matched to its exact expectation under stationary
    // AR(1) chains restarted in each stay: with S(n) = Σ_{i,j<n} φ^|i−j| and m(n) = Σ_{j<n} φ^j, a patient contributes
    // E[A] ∝ Σ_j [(n_j − 1)·φ − 2·(S(n_j) − m(n_j))/N] + P·Σ_j S(n_j)/N² (P its pairs) and E[B] ∝ N − Σ_j S(n_j)/N.
    // φ solves E[A](φ)/E[B](φ) = A/B, consistent as patients grow; what remains is a ratio estimator's O(1/patients) bias.
    // Patients without a pair, or with only two measurements (whose demeaned pair is always −½ of the squares), carry no
    // information and are left out.
    // Demeaning by the patient's mean rather than each stay's keeps the information in short stays of patients with
    // several (by stay one value per stay is lost, and at a tenth of the lab density the error doubled), at a price: the
    // expected ratio is not monotone in φ. A patient whose single-value stay sits beside a stay of 5 to 20 values sees
    // its ratio rise and then fall again as φ nears 1 (the long stay turns constant and its offset from the lone value
    // dominates), so one observed ratio can match two φ several tenths apart: for stays [1, 8] alone, φ = 0.99 and about
    // 0.39. When the curve has several roots, the one nearest the per-stay demeaned estimate is taken: the same ratio
    // with each stay's own mean removed, whose expectation (the single-stay case of the formulas above) rises with φ, so
    // it is consistent and unambiguous, only noisier. Without a stay of three measurements there is no such estimate and
    // the smallest root is taken.
    private sealed class DemeanedLag
    {
        // The clustered error is too small on few patients: over simulated sparse runs of the default model (150 to 300
        // patients, 0.02 to 0.1 of the lab density) the estimates' root mean square error was 1.1 to 1.3 times it.
        private const double ErrorInflation = 1.25;

        // Per stay length n, the coefficients of S(n) and m(n) in Σ E[A], and of S(n) in Σ E[B]; sorted, so sums are
        // taken in one order on every machine.
        private readonly SortedDictionary<int, (double S, double M, double B)> _coefficients = [];

        // Stays of at least three values by length, for the per-stay demeaned estimate.
        private readonly SortedDictionary<int, long> _stays = [];
        private double _products;
        private double _squares;
        private double _pairs;

        private double _measurements;
        private double _stayProducts;
        private double _staySquares;

        // Per patient, for the standard error: Σ products², Σ products·squares and Σ squares².
        private double _productsSquared;
        private double _productsBySquares;
        private double _squaresSquared;

        // Adds one patient: its normal scores in stay order and its stays' lengths in that order.
        public void Add(ReadOnlySpan<double> scores, List<int> stayLengths)
        {
            int first = 0;
            foreach (int length in stayLengths)
            {
                AddStay(scores.Slice(first, length));
                first += length;
            }

            int count = scores.Length;
            int pairs = count - stayLengths.Count;
            if (pairs < 1 || count < 3)
            {
                return;
            }

            double mean = Mean(scores);
            double patientProducts = 0;
            double patientSquares = 0;
            first = 0;
            foreach (int length in stayLengths)
            {
                (double products, double squares) = Lagged(scores.Slice(first, length), mean);
                patientProducts += products;
                patientSquares += squares;
                (double s, double m, double b) = _coefficients.GetValueOrDefault(length);
                _coefficients[length] = (s - (2.0 / count) + ((double)pairs / count / count), m + (2.0 / count), b + (1.0 / count));
                first += length;
            }

            _products += patientProducts;
            _squares += patientSquares;
            _productsSquared += patientProducts * patientProducts;
            _productsBySquares += patientProducts * patientSquares;
            _squaresSquared += patientSquares * patientSquares;
            _pairs += pairs;

            _measurements += count;
        }

        // The standard error of the estimate lag1: that of the ratio ρ = A/B, the patient-clustered sqrt(Σ (A_i − ρ·B_i)²) / B,
        // over its slope in φ. The pairs of short stays move the ratio little, so φ is then barely identified and its error
        // large; infinite where the expected ratio does not rise with φ.
        public double StandardError(double lag1)
        {
            if (!(_squares > 0))
            {
                return double.PositiveInfinity;
            }

            double ratio = _products / _squares;
            double low = Math.Max(lag1 - LagStep, -MaxLag);
            double high = Math.Min(lag1 + LagStep, MaxLag);
            double slope = (PatientExcess(high, ratio) - PatientExcess(low, ratio)) / (high - low);
            double residual = _productsSquared - (2 * ratio * _productsBySquares) + (ratio * ratio * _squaresSquared);
            return slope > 0 ? ErrorInflation * Math.Sqrt(Math.Max(residual, 0)) / _squares / slope : double.PositiveInfinity;
        }

        // The root of the patient-level match nearest the per-stay demeaned estimate (see the class comment); an observed
        // ratio below every expected one gives −MaxLag, one above every expected one the φ of the highest. 0 without data.
        public double Lag1()
        {
            if (!(_squares > 0))
            {
                return 0;
            }

            double ratio = _products / _squares;
            List<double> roots = Roots(phi => PatientExcess(phi, ratio), out double highest);
            if (roots.Count == 0)
            {
                return highest;
            }

            if (roots.Count == 1 || !(_staySquares > 0))
            {
                return roots[0];
            }

            double stayRatio = _stayProducts / _staySquares;
            List<double> stayRoots = Roots(phi => StayExcess(phi, stayRatio), out double stayHighest);
            double guide = stayRoots.Count > 0 ? stayRoots[0] : stayHighest;
            return roots.MinBy(root => Math.Abs(root - guide));
        }

        private static double Mean(ReadOnlySpan<double> scores)
        {
            double total = 0;
            foreach (double score in scores)
            {
                total += score;
            }

            return total / scores.Length;
        }

        // Σ u_t·u_{t+1} and Σ u_t² over one stay, u its scores less mean.
        private static (double Products, double Squares) Lagged(ReadOnlySpan<double> stay, double mean)
        {
            double products = 0;
            double squares = 0;
            for (int t = 0; t < stay.Length; t++)
            {
                double u = stay[t] - mean;
                squares += u * u;
                if (t + 1 < stay.Length)
                {
                    products += u * (stay[t + 1] - mean);
                }
            }

            return (products, squares);
        }

        // S(n) = Σ_{i,j<n} φ^|i−j| and m(n) = Σ_{j<n} φ^j in closed form, for |φ| < 1.
        private static (double MatrixSum, double FirstRowSum) Sums(int n, double phi)
        {
            double power = Power(phi, n);
            return ((n * (1 + phi) / (1 - phi)) - (2 * phi * (1 - power) / ((1 - phi) * (1 - phi))), (1 - power) / (1 - phi));
        }

        // Every φ on [−MaxLag, MaxLag] where excess changes sign, in ascending order: each sign change on a grid of LagStep,
        // refined by bisection, with −MaxLag itself when the excess is not negative there. Also the grid φ of the highest
        // excess, for when there is no root.
        private static List<double> Roots(Func<double, double> excess, out double highest)
        {
            List<double> roots = [];
            int steps = (int)Math.Round(2 * MaxLag / LagStep);
            double previous = -MaxLag;
            double previousExcess = excess(previous);
            highest = previous;
            double highestExcess = previousExcess;
            if (previousExcess >= 0)
            {
                roots.Add(previous);
            }

            for (int i = 1; i <= steps; i++)
            {
                double phi = -MaxLag + (i * LagStep);
                double current = excess(phi);
                if ((previousExcess >= 0) != (current >= 0))
                {
                    roots.Add(Bisect(excess, previous, phi));
                }

                if (current > highestExcess)
                {
                    highest = phi;
                    highestExcess = current;
                }

                previous = phi;
                previousExcess = current;
            }

            return roots;
        }

        // Narrows [low, high], whose ends' excesses differ in sign, to the root between.
        private static double Bisect(Func<double, double> excess, double low, double high)
        {
            bool lowNegative = excess(low) < 0;
            for (int i = 0; i < BisectionSteps; i++)
            {
                double middle = (low + high) / 2;
                if ((excess(middle) < 0) == lowNegative)
                {
                    low = middle;
                }
                else
                {
                    high = middle;
                }
            }

            return (low + high) / 2;
        }

        private void AddStay(ReadOnlySpan<double> stay)
        {
            if (stay.Length < 3)
            {
                return;
            }

            (double products, double squares) = Lagged(stay, Mean(stay));
            _stayProducts += products;
            _staySquares += squares;
            _stays[stay.Length] = _stays.GetValueOrDefault(stay.Length) + 1;
        }

        // E[A]/E[B] − ratio for the patient-level demeaning (E[B] > 0).
        private double PatientExcess(double phi, double ratio)
        {
            double products = phi * _pairs;
            double squares = _measurements;
            foreach ((int length, (double s, double m, double b)) in _coefficients)
            {
                (double matrixSum, double firstRowSum) = Sums(length, phi);
                products += (s * matrixSum) + (m * firstRowSum);
                squares -= b * matrixSum;
            }

            return (products / squares) - ratio;
        }

        // E[A]/E[B] − ratio for the per-stay demeaning: each stay is its own patient of one stay.
        private double StayExcess(double phi, double ratio)
        {
            double products = 0;
            double squares = 0;
            foreach ((int n, long stays) in _stays)
            {
                (double matrixSum, double firstRowSum) = Sums(n, phi);
                products += stays * (((n - 1) * phi) - (2 * (matrixSum - firstRowSum) / n) + ((n - 1) * matrixSum / n / n));
                squares += stays * (n - (matrixSum / n));
            }

            return (products / squares) - ratio;
        }
    }

    // The measurements of the patients with the smallest keys that fit the budget, each patient's complete.
    private sealed class ItemSample(int budget)
    {
        private readonly SortedSet<ulong> _keys = [];
        private readonly Dictionary<ulong, List<Measurement>> _patients = [];
        private ulong? _threshold;
        private long _count;

        public IReadOnlyDictionary<ulong, List<Measurement>> Patients => _patients;

        public void Add(ulong patient, Measurement measurement)
        {
            if (patient >= _threshold)
            {
                return;
            }

            if (!_patients.TryGetValue(patient, out List<Measurement>? measurements))
            {
                measurements = [];
                _patients.Add(patient, measurements);
                _keys.Add(patient);
            }

            measurements.Add(measurement);
            _count++;
            while (_count > budget)
            {
                ulong largest = _keys.Max;
                _keys.Remove(largest);
                _count -= _patients[largest].Count;
                _patients.Remove(largest);
                _threshold = largest;
            }
        }
    }
}
