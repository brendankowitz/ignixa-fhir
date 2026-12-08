// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.DataQuality;

/// <summary>
/// The values the leaf faults write, shared by <see cref="DataQualityPipeline"/> and the cohort engine so that both inject,
/// and the cohort learner recognises, the same messiness. Frozen: changing one changes generated output.
/// </summary>
public static class FaultValues
{
    /// <summary>The run of underscores <see cref="FaultKind.PlaceholderText"/> writes.</summary>
    public const string Placeholder = "___";

    /// <summary>The placeholder number <see cref="FaultKind.SentinelValue"/> writes, without decimals.</summary>
    public const int SentinelValue = 999_999;

    /// <summary>What <see cref="FaultKind.TrailingWhitespace"/> appends: one space.</summary>
    public const string TrailingWhitespace = " ";

    /// <summary>The status <see cref="FaultKind.CorrectedStatus"/> writes in place of <c>final</c>.</summary>
    public const string CorrectedStatus = "corrected";

    /// <summary>
    /// The value <see cref="FaultKind.FloatNoise"/> writes for <paramref name="value"/>: the next representable double above
    /// it, as a computation in binary floating point leaves a short decimal. Written in shortest round-trip form,
    /// <c>12.3</c> becomes <c>12.300000000000002</c>.
    /// </summary>
    public static double WithFloatNoise(double value) => Math.BitIncrement(value);
}
