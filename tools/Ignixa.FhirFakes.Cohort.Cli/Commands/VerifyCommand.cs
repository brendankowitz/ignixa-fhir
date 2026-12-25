// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Cli.Corpus;
using Ignixa.FhirFakes.Cohort.Cli.Verification;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Verification;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// The <c>verify</c> verb: re-profiles a sample (a run directory, or any corpus <see cref="CorpusReader"/> reads) with the
/// learner and diffs it against a model (<see cref="ModelVerifier"/>), validates a deterministic sample of it as R4
/// (<see cref="SampledR4Validator"/>), and writes <c>verify.json</c> and <c>verify.md</c>.
/// </summary>
/// <remarks>
/// <para>The model is read like <c>run</c>'s (<see cref="ModelLayerOptions"/>), so the flags a run was made with verify it;
/// its <c>support.verification</c> sets the thresholds, and <c>--set support.verification.&lt;kind&gt;=x</c> overrides one.
/// Records are recognized by the profiles the engine writes under that model, unless <c>--kinds</c> names a kind map.</para>
/// <para>Exit <see cref="ExitCodes.Ok"/> only when no check fails (warnings and skips do not fail) and at least one
/// statistical check is measured (or <c>--allow-unmeasured</c> is given); else <see cref="ExitCodes.Error"/>: a failed
/// check, a sample too small for any statistical check to be measured (every one skipped; its reports are written and
/// say it failed), or an input error (an unreadable model, thresholds or kind map, a sample without records, a malformed
/// line), which writes no report. The reports go to <c>_verify</c> under a sample directory, to <c>&lt;file&gt;.verify</c>
/// beside a sample file, or to <c>--report</c>. Standard
/// output gets one summary line, then every warned check, one per line. Standard error gets every failed check, one per
/// line, then the coverage message: with no statistical check measured, why and how to measure one (prefixed
/// <c>Warning:</c> when <c>--allow-unmeasured</c> accepts it), or with fewer than half measured, how many. A learner defect is reported as <c>internal error: &lt;Type&gt;</c> with its stack trace.
/// The reports hold no timestamp, so verifying one sample twice writes identical bytes.</para>
/// </remarks>
internal static class VerifyCommand
{
    /// <summary>The report directory under a sample directory when <c>--report</c> is not given.</summary>
    public const string DefaultReportDirectory = "_verify";

    /// <summary>Appended to a sample file's path for its report directory when <c>--report</c> is not given.</summary>
    public const string FileReportSuffix = ".verify";

    public const string JsonReport = "verify.json";

    public const string MarkdownReport = "verify.md";

    /// <summary>Accepts a verification in which no statistical check could be measured.</summary>
    public const string AllowUnmeasuredFlag = "--allow-unmeasured";

    // The learner's options for profiling a sample: learn's defaults, so a cell is measured when learn would write it.
    private static readonly LearnOptions DefaultLearnOptions = new();

    public static Command Create()
    {
        var sampleOption = new Option<string>("--sample")
        {
            Description = "The sample to verify: a run directory (or any corpus learn reads: a directory, a .zip, a .ndjson or .ndjson.gz file)",
            Required = true,
        };
        var modelLayers = new ModelLayerOptions();
        var kindsOption = new Option<FileInfo?>("--kinds")
        {
            Description = "Kind map naming each record's kind; defaults to the profiles the engine writes under the model",
        };
        var reportOption = new Option<string?>("--report")
        {
            Description = $"Directory for {JsonReport} and {MarkdownReport}; defaults to {DefaultReportDirectory} under a --sample directory, or <file>{FileReportSuffix} beside a --sample file",
        };
        var allowUnmeasuredOption = new Option<bool>(AllowUnmeasuredFlag)
        {
            Description = "Accept a sample too small for any statistical check to be measured (every one skipped); without it such a verification exits 1",
        };

        var command = new Command(
            "verify",
            "Verify a sample against a model: re-learn it and diff every section, validate sampled resources as R4, census its " +
            "references and check every kind is catalogued. Thresholds are the model's support.verification");
        command.Options.Add(sampleOption);
        modelLayers.AddTo(command);
        command.Options.Add(kindsOption);
        command.Options.Add(reportOption);
        command.Options.Add(allowUnmeasuredOption);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            TextWriter output = parseResult.InvocationConfiguration.Output;
            TextWriter error = parseResult.InvocationConfiguration.Error;
            try
            {
                // Hands control back first: Ctrl+C is handled only once this action has returned its task, and what follows can
                // run for minutes without awaiting anything incomplete.
                await Task.Yield();
                EffectiveModel expected = await modelLayers.LoadAsync(parseResult, cancellationToken);
                VerificationThresholds thresholds = Thresholds(expected);
                KindMap kinds = parseResult.GetValue(kindsOption) is { } kindsFile
                    ? await KindMapFiles.ReadAsync(kindsFile, cancellationToken)
                    : EngineKinds(expected);
                string sample = parseResult.GetValue(sampleOption)!;
                bool allowUnmeasured = parseResult.GetValue(allowUnmeasuredOption);
                VerificationReport report = (await VerifyAsync(sample, expected, thresholds, kinds, cancellationToken)) with
                {
                    RequireMeasured = !allowUnmeasured,
                };
                string reportDirectory = Path.GetFullPath(parseResult.GetValue(reportOption) ?? DefaultReportDirectoryOf(sample));

                // Both or neither: the pair always describes one verification.
                await AtomicFile.WriteAllAsync(
                    [
                        (new FileInfo(Path.Combine(reportDirectory, JsonReport)), Encoding.UTF8.GetBytes(report.ToJson())),
                        (new FileInfo(Path.Combine(reportDirectory, MarkdownReport)), Encoding.UTF8.GetBytes(report.ToMarkdown())),
                    ],
                    "report",
                    cancellationToken);

                await output.WriteLineAsync($"{report.Summary()} Reports in {reportDirectory}.");
                foreach (VerificationCheck check in report.Checks.Where(check => check.Status == CheckStatus.Warn))
                {
                    await output.WriteLineAsync(check.ToString());
                }

                foreach (VerificationCheck check in report.Checks.Where(check => check.Status == CheckStatus.Fail))
                {
                    await error.WriteLineAsync(check.ToString());
                }

                await ReportCoverageAsync(report, allowUnmeasured, error);
                return report.Passed ? ExitCodes.Ok : ExitCodes.Error;
            }
            catch (CommandFailedException failure)
            {
                await error.WriteLineAsync(failure.Message);
                return failure.ExitCode;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await error.WriteLineAsync("verify was cancelled; no report was written.");
                return ExitCodes.Error;
            }
            catch (LearnerInternalException exception)
            {
                return await InternalErrorReport.WriteAsync(error, exception);
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                // What a malformed or unreadable sample provokes; corpus and learner errors carry their own location and
                // name no local path. Anything else is a defect and surfaces with its stack trace.
                await error.WriteLineAsync(exception.Message);
                return ExitCodes.Error;
            }
        });

        return command;
    }

    // The reports' directory without --report: _verify inside a sample directory, <file>.verify beside a sample file.
    internal static string DefaultReportDirectoryOf(string sample) =>
        Directory.Exists(sample) ? Path.Combine(sample, DefaultReportDirectory) : Path.TrimEndingDirectorySeparator(sample) + FileReportSuffix;

    /// <summary>
    /// Says on standard error how few statistical checks the sample could speak to: that none could (and, unless
    /// <paramref name="allowUnmeasured"/>, that this fails the verification, as the report's verdict already says), or
    /// how many of them when fewer than half.
    /// </summary>
    private static async Task ReportCoverageAsync(VerificationReport report, bool allowUnmeasured, TextWriter error)
    {
        (int measured, int total) = report.StatisticalCoverage();
        if (measured == 0)
        {
            string reason = string.Create(
                CultureInfo.InvariantCulture,
                $"no statistical check could be measured: the sample is too small for --min-patients-per-cell {DefaultLearnOptions.MinPatientsPerCell} " +
                $"(learn's default, which verify applies); measured 0 of {total} statistical checks.");
            await error.WriteLineAsync(allowUnmeasured
                ? $"Warning: {reason} Accepted with {AllowUnmeasuredFlag}."
                : $"{reason} Verify a larger sample, or pass {AllowUnmeasuredFlag} to accept it.");
            return;
        }

        if (measured * 2 < total)
        {
            await error.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"Warning: measured {measured} of {total} statistical checks; the sample was too small for the rest, which were skipped."));
        }
    }

    // Reads the sample once: every record feeds the learner (which rejects a malformed line with its location) and then
    // the R4 sample.
    private static async Task<VerificationReport> VerifyAsync(
        string sample, EffectiveModel expected, VerificationThresholds thresholds, KindMap kinds, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(sample) && !File.Exists(sample))
        {
            // The reader's own message names --input, learn's option.
            throw Failed($"--sample {Path.GetFileName(Path.TrimEndingDirectorySeparator(sample))}: no such file or directory.");
        }

        // Weighs the sample over the model's panels only, so the panel checks compare the model's own panels.
        var learner = ModelLearner.ForVerification(kinds, DefaultLearnOptions, expected.Model);
        var validator = new SampledR4Validator();
        var reader = new CorpusReader();
        await foreach (CorpusRecord record in reader.ReadAsync(sample, cancellationToken))
        {
            // The reader observes the token only between reads, which many records can come from.
            cancellationToken.ThrowIfCancellationRequested();
            learner.Observe(record);
            validator.Observe(record);
        }

        if (reader.Records == 0)
        {
            throw Failed(string.Create(
                CultureInfo.InvariantCulture,
                $"There are no records to verify in --sample ({reader.Files} NDJSON files read, {reader.IgnoredFiles} other files ignored)."));
        }

        JsonObject learned;
        try
        {
            learned = learner.CompleteExact();
        }
        catch (InvalidOperationException exception)
        {
            throw Failed($"Could not profile the sample: {exception.Message}");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return ModelVerifier.Verify(expected, learned).With(validator.Checks(thresholds.R4Errors));
    }

    private static VerificationThresholds Thresholds(EffectiveModel model)
    {
        try
        {
            return VerificationThresholds.Of(model.Model);
        }
        catch (ModelValidationException exception)
        {
            throw Failed($"The model's verification thresholds are invalid: {string.Join("; ", exception.Errors)}");
        }
    }

    private static KindMap EngineKinds(EffectiveModel model)
    {
        try
        {
            return KindMap.ForEngine(model);
        }
        catch (ModelValidationException exception)
        {
            throw Failed($"The model's profiles cannot tell the kinds apart; give --kinds: {string.Join("; ", exception.Errors)}");
        }
    }

    private static CommandFailedException Failed(string message) => new(ExitCodes.Error, message);
}
