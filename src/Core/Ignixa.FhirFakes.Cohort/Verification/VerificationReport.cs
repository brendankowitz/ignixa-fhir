// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Ignixa.FhirFakes.Cohort.Verification;

/// <summary>
/// The result of verifying a sample against a model: every check in a fixed order, and their renderings as JSON
/// (<see cref="ToJson"/>) and Markdown (<see cref="ToMarkdown"/>). Both renderings are pure functions of the report (no
/// timestamp or machine detail), so verifying one sample twice gives identical bytes. Immutable.
/// </summary>
/// <param name="ModelHash">The expected model's hash.</param>
/// <param name="SamplePatients">Distinct patients in the sample.</param>
/// <param name="SampleRecords">Records in the sample.</param>
/// <param name="Thresholds">The thresholds the checks used.</param>
/// <param name="Checks">Every check, in the order they were made.</param>
internal sealed record VerificationReport(
    string ModelHash,
    long SamplePatients,
    long SampleRecords,
    VerificationThresholds Thresholds,
    IReadOnlyList<VerificationCheck> Checks)
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        NewLine = "\n",

        // Keeps JSONPaths such as $.items.lab['718-7'] readable; the file is never embedded in HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Gets whether a report in which no statistical check was measured fails (<c>verify</c> without
    /// <c>--allow-unmeasured</c>); false by default, when only failed checks fail it.
    /// </summary>
    public bool RequireMeasured { get; init; }

    /// <summary>
    /// Whether no check failed (warnings and skips never fail) and, when <see cref="RequireMeasured"/>, at least one
    /// statistical check was measured.
    /// </summary>
    public bool Passed => Checks.All(check => check.Status != CheckStatus.Fail) && !Unmeasured;

    // Fails the report on coverage alone: measurement was required and no statistical check was measured.
    private bool Unmeasured => RequireMeasured && StatisticalCoverage().Measured == 0;

    /// <summary>The checks with <paramref name="status"/>.</summary>
    public int Count(CheckStatus status) => Checks.Count(check => check.Status == status);

    /// <summary>
    /// How many statistical checks (<see cref="VerificationThresholds.IsStatistical"/>) the sample could be measured
    /// against (those with a <see cref="VerificationCheck.Measured"/> value, not skipped or failed outright), of how many
    /// were made.
    /// </summary>
    public (int Measured, int Total) StatisticalCoverage()
    {
        VerificationCheck[] statistical = [.. Checks.Where(check => VerificationThresholds.IsStatistical(check.Name))];
        return (statistical.Count(check => check.Measured is not null), statistical.Length);
    }

    /// <summary>A copy with <paramref name="checks"/> appended, such as checks made outside the library.</summary>
    public VerificationReport With(IEnumerable<VerificationCheck> checks) => this with { Checks = [.. Checks, .. checks] };

    /// <summary>One line: the result and the count of each outcome.</summary>
    public string Summary() => string.Create(
        CultureInfo.InvariantCulture,
        $"Verification {(Passed ? "passed" : Unmeasured ? "FAILED (no statistical check measured)" : "FAILED")}: {Count(CheckStatus.Fail)} failed, {Count(CheckStatus.Warn)} warned, {Count(CheckStatus.Pass)} passed, {Count(CheckStatus.Skip)} skipped of {Checks.Count} checks.");

    /// <summary>
    /// Renders <c>{passed, modelHash, sample:{patients, records}, summary:{checks, passed, failed, skipped, warned,
    /// statistical:{measured, total, required}}, thresholds:{...}, checks:[{name, path, status, measured, threshold, note}]}</c>,
    /// indented with <c>\n</c> line ends; <c>passed</c> is <see cref="Passed"/>.
    /// </summary>
    public string ToJson()
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("passed", Passed);
            writer.WriteString("modelHash", ModelHash);
            writer.WriteStartObject("sample");
            writer.WriteNumber("patients", SamplePatients);
            writer.WriteNumber("records", SampleRecords);
            writer.WriteEndObject();
            writer.WriteStartObject("summary");
            writer.WriteNumber("checks", Checks.Count);
            writer.WriteNumber("passed", Count(CheckStatus.Pass));
            writer.WriteNumber("failed", Count(CheckStatus.Fail));
            writer.WriteNumber("skipped", Count(CheckStatus.Skip));
            writer.WriteNumber("warned", Count(CheckStatus.Warn));
            (int measured, int statistical) = StatisticalCoverage();
            writer.WriteStartObject("statistical");
            writer.WriteNumber("measured", measured);
            writer.WriteNumber("total", statistical);
            writer.WriteBoolean("required", RequireMeasured);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteStartObject("thresholds");
            foreach ((string name, double value) in Thresholds.All())
            {
                writer.WriteNumber(name, value);
            }

            writer.WriteEndObject();
            writer.WriteStartArray("checks");
            foreach (VerificationCheck check in Checks)
            {
                writer.WriteStartObject();
                writer.WriteString("name", check.Name);
                writer.WriteString("path", check.Path);
                writer.WriteString("status", check.StatusName);
                WriteNullable(writer, "measured", check.Measured);
                WriteNullable(writer, "threshold", check.Threshold);
                if (check.Note is null)
                {
                    writer.WriteNull("note");
                }
                else
                {
                    writer.WriteString("note", check.Note);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    /// <summary>
    /// Renders the result, the failed checks, then every check, as Markdown tables with one row per check:
    /// <c>| status | name | `path` | measured | threshold | note |</c>, status <c>pass</c>, <c>FAIL</c> or <c>skip</c>.
    /// </summary>
    public string ToMarkdown()
    {
        var markdown = new StringBuilder();
        markdown.Append("# Cohort verification\n\n");
        markdown.Append(CultureInfo.InvariantCulture, $"Result: **{(Passed ? "PASS" : "FAIL")}**. {Summary()}\n\n");
        markdown.Append(CultureInfo.InvariantCulture, $"Expected model hash `{ModelHash}`; the sample holds {SamplePatients} patients and {SampleRecords} records.\n\n");
        markdown.Append("Thresholds: ")
            .AppendJoin(", ", Thresholds.All().Select(kind => string.Create(CultureInfo.InvariantCulture, $"{kind.Name} {kind.Value}")))
            .Append(".\n");
        if (Count(CheckStatus.Fail) > 0)
        {
            markdown.Append("\n## Failed checks\n\n");
            AppendTable(markdown, Checks.Where(check => check.Status == CheckStatus.Fail));
        }

        if (Count(CheckStatus.Warn) > 0)
        {
            markdown.Append("\n## Warnings\n\n");
            AppendTable(markdown, Checks.Where(check => check.Status == CheckStatus.Warn));
        }

        markdown.Append("\n## All checks\n\n");
        AppendTable(markdown, Checks);
        return markdown.ToString();
    }

    private static void AppendTable(StringBuilder markdown, IEnumerable<VerificationCheck> checks)
    {
        markdown.Append("| Status | Check | Path | Measured | Threshold | Note |\n");
        markdown.Append("|---|---|---|---|---|---|\n");
        foreach (VerificationCheck check in checks)
        {
            // Failures and warnings stand out in a long table.
            string status = check.Status is CheckStatus.Fail or CheckStatus.Warn ? check.StatusName.ToUpperInvariant() : check.StatusName;
            markdown.Append(CultureInfo.InvariantCulture, $"| {status} | {check.Name} | `{Cell(check.Path)}` | {Number(check.Measured)} | {Number(check.Threshold)} | {Cell(check.Note ?? string.Empty)} |\n");
        }
    }

    private static string Number(double? value) => value is { } number ? number.ToString(CultureInfo.InvariantCulture) : string.Empty;

    // A table cell holds no pipe or line break of its own.
    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static void WriteNullable(Utf8JsonWriter writer, string name, double? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
        }
        else
        {
            writer.WriteNull(name);
        }
    }
}
