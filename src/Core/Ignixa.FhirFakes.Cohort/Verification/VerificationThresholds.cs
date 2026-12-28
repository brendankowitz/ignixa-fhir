// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Verification;

/// <summary>
/// How far a sample may stray from its model in each kind of verification check, read from the model's
/// <c>support.verification</c> (<c>{"&lt;kind&gt;": number}</c>; the shipped default model carries every kind, and these
/// code defaults, equal to it, only fill kinds a model lacks), so a model, a layer or
/// <c>--set support.verification.&lt;kind&gt;=x</c> can tighten or loosen any of them. Immutable.
/// </summary>
/// <remarks>
/// <para>Each statistical kind is a floor: the error the learner makes even on an endless sample. <see cref="ModelVerifier"/>
/// adds <see cref="Z"/> standard errors of sampling over the exact patients or records the learner records for each cell
/// (<c>support.&lt;section&gt;.cells</c>), so the allowance shrinks as 1/√n: loose for a 200-patient sample, close to the
/// floor for a large one. A check whose allowance leaves it unable to fail is skipped as not identifiable.</para>
/// <para>The floors carry the learner's known errors: on clean default-model samples at the correlated tier (200 patients
/// at lab density 0.5, 1,000 to 1,500 at lab density 0.1) the baseline analyzer's worst share error per sample was 0.06
/// to 0.17 and its worst lag-1 error 0.05 to 0.11, sampling included; the picks distinct-pick catalog weights rest on are
/// not independent within a parent; and learned quantile tables are windowed means of sketch buckets rather than exact order
/// statistics. Cells too thin for the learner to write are skipped, never failed.</para>
/// </remarks>
internal sealed record VerificationThresholds
{
    /// <summary>The <c>support</c> member holding thresholds.</summary>
    public const string SupportProperty = "verification";

    /// <summary>Kolmogorov-Smirnov distance between a quantile table and its learned table, after rounding.</summary>
    public const string QuantilesName = "quantiles";

    /// <summary>Largest relative percentile difference, beyond one count, of a volume group's counts in one LOS bin.</summary>
    public const string CountsName = "counts";

    /// <summary>Absolute difference of a share: a chain's, deceased, ED, ICU, culture positivity, resistance.</summary>
    public const string SharesName = "shares";

    /// <summary>Largest absolute difference of a categorical's or catalog's normalized weights.</summary>
    public const string WeightsName = "weights";

    /// <summary>As <see cref="WeightsName"/>, for catalogs whose codes never repeat within a parent.</summary>
    public const string DistinctPickWeightsName = "distinctPickWeights";

    /// <summary>Largest absolute difference of a panel correlation matrix's elements.</summary>
    public const string CorrelationName = "correlation";

    /// <summary>Largest absolute difference of a baseline's share or lag-1.</summary>
    public const string BaselinesName = "baselines";

    /// <summary>Standard errors of sampling added to a floor where a cell's trial count is known.</summary>
    public const string ZName = "z";

    /// <summary>References on one reference path that name no resource in the sample.</summary>
    public const string UnresolvedReferencesName = "unresolvedReferences";

    /// <summary>Records whose kind is none of the closed catalogue's.</summary>
    public const string UnclassifiedRecordsName = "unclassifiedRecords";

    /// <summary>Error and fatal issues of the sampled R4 validation, per resource kind.</summary>
    public const string R4ErrorsName = "r4Errors";

    /// <summary>Absolute difference of a catalogued fault's learned rate on a kind from the model's, scaled and clamped to 1.</summary>
    public const string FaultRatesName = "faultRates";

    /// <summary>Messiness the learner found but could not classify as a catalogued fault; reported as a warning.</summary>
    public const string UnclassifiedFaultsName = "unclassifiedFaults";

    // The kinds that compare a learned statistic with the model's under a sampling allowance, and so can be skipped when the
    // sample is too small to speak to them; the census, catalogue and R4 checks count problems and are always measured.
    private static readonly string[] StatisticalKinds =
        [QuantilesName, CountsName, SharesName, WeightsName, DistinctPickWeightsName, CorrelationName, BaselinesName, FaultRatesName];

    private static readonly (string Name, Func<VerificationThresholds, double> Get, Func<VerificationThresholds, double, VerificationThresholds> Set)[] Kinds =
    [
        (QuantilesName, thresholds => thresholds.Quantiles, (thresholds, value) => thresholds with { Quantiles = value }),
        (CountsName, thresholds => thresholds.Counts, (thresholds, value) => thresholds with { Counts = value }),
        (SharesName, thresholds => thresholds.Shares, (thresholds, value) => thresholds with { Shares = value }),
        (WeightsName, thresholds => thresholds.Weights, (thresholds, value) => thresholds with { Weights = value }),
        (DistinctPickWeightsName, thresholds => thresholds.DistinctPickWeights, (thresholds, value) => thresholds with { DistinctPickWeights = value }),
        (CorrelationName, thresholds => thresholds.Correlation, (thresholds, value) => thresholds with { Correlation = value }),
        (BaselinesName, thresholds => thresholds.Baselines, (thresholds, value) => thresholds with { Baselines = value }),
        (FaultRatesName, thresholds => thresholds.FaultRates, (thresholds, value) => thresholds with { FaultRates = value }),
        (ZName, thresholds => thresholds.Z, (thresholds, value) => thresholds with { Z = value }),
        (UnresolvedReferencesName, thresholds => thresholds.UnresolvedReferences, (thresholds, value) => thresholds with { UnresolvedReferences = value }),
        (UnclassifiedRecordsName, thresholds => thresholds.UnclassifiedRecords, (thresholds, value) => thresholds with { UnclassifiedRecords = value }),
        (R4ErrorsName, thresholds => thresholds.R4Errors, (thresholds, value) => thresholds with { R4Errors = value }),
    ];

    /// <summary>KS floor: sketch and knot-window error, and what the rounding tolerance leaves.</summary>
    public double Quantiles { get; init; } = 0.05;

    /// <summary>Relative percentile floor; a doubled density measures about 0.65 to 1.</summary>
    public double Counts { get; init; } = 0.1;

    /// <summary>Share floor: four-decimal rounding and estimator slack.</summary>
    public double Shares { get; init; } = 0.01;

    /// <summary>Weight floor, which is the whole threshold for catalogs without a known pick count.</summary>
    public double Weights { get; init; } = 0.05;

    /// <summary>Weight floor of catalogs whose codes never repeat within a parent, so whose picks are not independent.</summary>
    public double DistinctPickWeights { get; init; } = 0.06;

    /// <summary>Correlation floor.</summary>
    public double Correlation { get; init; } = 0.05;

    /// <summary>Baseline floor for a share or lag-1, beside the sampling allowance.</summary>
    public double Baselines { get; init; } = 0.1;

    /// <summary>
    /// Fault-rate floor: the learner reads each catalogued fault from its bytes and counts it over the records that could
    /// show it, which is the engine's injection probability, so only the six-decimal rounding and slack remain.
    /// </summary>
    public double FaultRates { get; init; } = 0.0005;

    /// <summary>Standard errors of sampling allowed; the trial counts used are lower bounds, so this is conservative.</summary>
    public double Z { get; init; } = 3;

    /// <summary>A clean run resolves every reference.</summary>
    public double UnresolvedReferences { get; init; }

    /// <summary>A clean run holds only catalogued kinds.</summary>
    public double UnclassifiedRecords { get; init; }

    /// <summary>A clean run is valid R4.</summary>
    public double R4Errors { get; init; }

    /// <summary>
    /// Whether checks of kind <paramref name="name"/> compare a learned statistic with the model's (quantiles, counts,
    /// shares, weights, correlations, baselines, fault rates), which a sample too small to speak to them skips, rather than
    /// count problems (references, the closed catalogue, R4 errors, unclassified faults).
    /// </summary>
    public static bool IsStatistical(string name) => StatisticalKinds.Contains(name, StringComparer.Ordinal);

    /// <summary>
    /// Returns the defaults overridden by <paramref name="model"/>'s <c>support.verification</c>, when present.
    /// </summary>
    /// <exception cref="ModelValidationException"><c>support.verification</c> is not an object, or names an unknown kind,
    /// or gives one a value that is not a finite number at least 0; every problem is reported at its JSONPath.</exception>
    public static VerificationThresholds Of(CohortModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var thresholds = new VerificationThresholds();
        if (!model.Support.TryGetValue(SupportProperty, out JsonElement verification))
        {
            return thresholds;
        }

        string path = ModelPath.Property(ModelPath.Property(ModelPath.Root, "support"), SupportProperty);
        if (verification.ValueKind != JsonValueKind.Object)
        {
            throw new ModelValidationException([new ModelError(path, $"Must be an object of thresholds keyed by check kind: {KindNames()}.")]);
        }

        List<ModelError> errors = [];
        foreach (JsonProperty property in verification.EnumerateObject())
        {
            string propertyPath = ModelPath.Property(path, property.Name);
            int kind = Array.FindIndex(Kinds, entry => entry.Name == property.Name);
            if (kind < 0)
            {
                errors.Add(new ModelError(propertyPath, $"'{property.Name}' is not a check kind; expected one of {KindNames()}."));
            }
            else if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetDouble(out double value) || !double.IsFinite(value) || value < 0)
            {
                errors.Add(new ModelError(propertyPath, "A threshold must be a finite number at least 0."));
            }
            else
            {
                thresholds = Kinds[kind].Set(thresholds, value);
            }
        }

        return errors.Count > 0 ? throw new ModelValidationException(errors) : thresholds;
    }

    /// <summary>Every kind's name and value, in a fixed order, for reports.</summary>
    public IEnumerable<(string Name, double Value)> All() => Kinds.Select(kind => (kind.Name, kind.Get(this)));

    private static string KindNames() => string.Join(", ", Kinds.Select(kind => kind.Name));
}
