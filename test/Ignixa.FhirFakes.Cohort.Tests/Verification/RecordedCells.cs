// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Verification;

namespace Ignixa.FhirFakes.Cohort.Tests.Verification;

/// <summary>
/// Finds the statistical checks of a report whose threshold did not come from a cell the learner recorded
/// (<c>support.&lt;section&gt;.cells</c>), which the verifier would otherwise size silently from
/// <c>minPatientsPerCell</c>.
/// </summary>
internal static class RecordedCells
{
    // The kinds whose allowance is sized from a cell's patients or records.
    private static readonly string[] StatisticalKinds =
    [
        VerificationThresholds.QuantilesName,
        VerificationThresholds.CountsName,
        VerificationThresholds.SharesName,
        VerificationThresholds.WeightsName,
        VerificationThresholds.DistinctPickWeightsName,
        VerificationThresholds.CorrelationName,
        VerificationThresholds.BaselinesName,
        VerificationThresholds.FaultRatesName,
    ];

    /// <summary>The measured (passed or failed) statistical checks of <paramref name="report"/>.</summary>
    public static VerificationCheck[] Measured(VerificationReport report) =>
        [.. report.Checks.Where(check => check.Status != CheckStatus.Skip && StatisticalKinds.Contains(check.Name, StringComparer.Ordinal))];

    /// <summary>The paths of <see cref="Measured"/> checks with no recorded cell in <paramref name="learned"/>.</summary>
    public static string[] Missing(VerificationReport report, JsonObject learned) =>
        [.. Measured(report).Where(check => Cell(learned, check) is null).Select(check => check.Path)];

    // A baseline's two parameters share the item's cell; every other check's path is its cell's.
    private static JsonNode? Cell(JsonObject learned, VerificationCheck check)
    {
        string section = check.Path.Split('.')[1];
        string path = check.Name == VerificationThresholds.BaselinesName ? check.Path[..check.Path.LastIndexOf('.')] : check.Path;
        return learned[SectionSupport.SupportProperty]?[section]?[CellSupport.Property]?[path];
    }
}
