// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;

namespace Ignixa.FhirFakes.Cohort.Verification;

/// <summary>
/// One verification check: what was compared (<see cref="Name"/>, the threshold kind of
/// <see cref="VerificationThresholds"/>, and <see cref="Path"/>, the model's JSONPath or another locator such as a
/// reference path), what was measured, and whether it is within the threshold. A measured value passes when it is at most
/// the threshold; every check measures a distance, an excess or a count of problems.
/// </summary>
/// <param name="Name">The check kind, one of the <c>*Name</c> constants of <see cref="VerificationThresholds"/>.</param>
/// <param name="Path">What was checked, e.g. <c>$.volumes.lab.counts.short</c> or <c>Observation.specimen</c>.</param>
/// <param name="Status">The outcome.</param>
/// <param name="Measured">The measured distance or count, rounded to <see cref="MeasuredDecimals"/>; <see langword="null"/>
/// when nothing could be measured.</param>
/// <param name="Threshold">The largest passing value, or <see langword="null"/> when the check was skipped.</param>
/// <param name="Note">Why a check was skipped or failed without a measure, or what the measure rests on.</param>
internal sealed record VerificationCheck(string Name, string Path, CheckStatus Status, double? Measured, double? Threshold, string? Note)
{
    /// <summary>Decimals measured values are rounded to, so reports are stable and readable.</summary>
    public const int MeasuredDecimals = 4;

    /// <summary>The status as reports write it: <c>pass</c>, <c>fail</c>, <c>skip</c> or <c>warn</c>.</summary>
    public string StatusName => Status switch
    {
        CheckStatus.Pass => "pass",
        CheckStatus.Fail => "fail",
        CheckStatus.Warn => "warn",
        _ => "skip",
    };

    /// <summary>
    /// A check passing when <paramref name="measured"/> is at most <paramref name="threshold"/>, both rounded to
    /// <see cref="MeasuredDecimals"/> first, so the report shows exactly the numbers that were compared.
    /// </summary>
    public static VerificationCheck Compare(string name, string path, double measured, double threshold, string? note = null)
    {
        double roundedMeasure = Round(measured);
        double roundedThreshold = Round(threshold);
        return new(name, path, roundedMeasure <= roundedThreshold ? CheckStatus.Pass : CheckStatus.Fail, roundedMeasure, roundedThreshold, note);
    }

    /// <summary>A check the sample fails outright: it holds what the model rules out.</summary>
    public static VerificationCheck Failed(string name, string path, double threshold, string note) => new(name, path, CheckStatus.Fail, null, threshold, note);

    /// <summary>A check reporting <paramref name="measured"/> problems that never fail verification; it has no threshold.</summary>
    public static VerificationCheck Warned(string name, string path, double measured, string note) => new(name, path, CheckStatus.Warn, Round(measured), null, note);

    /// <summary>A check the sample cannot speak to.</summary>
    public static VerificationCheck Skipped(string name, string path, string reason) => new(name, path, CheckStatus.Skip, null, null, $"skipped: {reason}");

    private static double Round(double value) => Math.Round(value, MeasuredDecimals, MidpointRounding.AwayFromZero) + 0.0;

    /// <summary>Returns <c>&lt;status&gt; &lt;name&gt; &lt;path&gt;: measured &lt;m&gt; (threshold &lt;t&gt;); &lt;note&gt;</c>.</summary>
    public override string ToString()
    {
        string measured = Measured is { } value
            ? string.Create(CultureInfo.InvariantCulture, $": measured {value} (threshold {Threshold})")
            : string.Empty;
        string note = Note is null ? string.Empty : $"; {Note}";
        return $"{StatusName} {Name} {Path}{measured}{note}";
    }
}
