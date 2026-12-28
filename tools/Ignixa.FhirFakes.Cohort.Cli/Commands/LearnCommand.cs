// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Cli.Corpus;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// The <c>learn</c> verb: streams a corpus (<see cref="CorpusReader"/>) through <see cref="ModelLearner"/> and writes the
/// learned model as a <c>--model</c> layer over the shipped default model, whose learned catalogs and weights replace the
/// default's (<see cref="LearnedLayer"/>), as do panels derived from a corpus whose lab draws the default panels do not
/// explain (<see cref="PanelAnalyzer"/>).
/// </summary>
/// <remarks>
/// <para>Every failure exits <see cref="ExitCodes.Error"/> with its location (<c>&lt;file&gt;:&lt;line&gt;</c> for a bad line,
/// the file or entry for a bad archive or gzip stream) and writes nothing: the layer is written atomically, and only once
/// learning has completed and the layer loads over the shipped default model and can drive the engine. A corpus with no
/// records, or none whose kind resolves, is a failure rather than an empty model; cancellation is a failure too. Messages
/// name files relative to <c>--input</c>, never by their local path.</para>
/// <para><c>fidelity</c> is not learned: the layer keeps the default (<c>correlated</c>) tiers, under which learned panels
/// and baselines are read. A run at another tier, as with <c>--fidelity labs=independent</c>, does not read them.</para>
/// <para>Standard output names the counts of records left out of learning. The layer does not hold them: they can be a
/// single patient's (<see cref="PublishedSupport"/>).</para>
/// </remarks>
internal static class LearnCommand
{
    private const string Description =
        "Learn a cohort model layer from an NDJSON corpus. Fidelity is not learned: runs of the layer use its panels and baselines " +
        "at the default correlated tiers, unless --fidelity selects another";

    public static Command Create()
    {
        var inputOption = new Option<string>("--input")
        {
            Description = "The corpus: a directory (read recursively), a .zip archive, or a .ndjson or .ndjson.gz file; .ndjson and " +
                ".ndjson.gz files are read, other files are skipped",
            Required = true,
        };
        var kindsOption = new Option<FileInfo>("--kinds")
        {
            Description = "Kind map naming each record's kind: {\"byProfile\":{\"<profile url>\":\"<Kind>\"},\"byFile\":{\"<file stem>\":\"<Kind>\"}}",
            Required = true,
        };
        var outOption = new Option<FileInfo>("--out")
        {
            Description = "Write the learned model layer (a --model file) here; nothing is written when learning fails",
            Required = true,
        };
        var minPatientsOption = new Option<int>("--min-patients-per-cell")
        {
            Description = "Suppress every learned cell (category, catalog entry, quantile table, correlation) resting on fewer patients",
            DefaultValueFactory = _ => 10,
        };
        var maxDuplicateIndexOption = new Option<long>("--max-duplicate-index")
        {
            Description = "Fail rather than hold more entries in the duplicate index, about one per record with a business identifier (16 to 24 bytes each)",
            DefaultValueFactory = _ => LearnOptions.DefaultMaxDuplicateIndexEntries,
        };

        var command = new Command("learn", Description);
        command.Options.Add(inputOption);
        command.Options.Add(kindsOption);
        command.Options.Add(outOption);
        command.Options.Add(minPatientsOption);
        command.Options.Add(maxDuplicateIndexOption);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            TextWriter output = parseResult.InvocationConfiguration.Output;
            TextWriter error = parseResult.InvocationConfiguration.Error;
            try
            {
                int minPatients = parseResult.GetValue(minPatientsOption);
                if (minPatients < 1)
                {
                    throw Failed($"--min-patients-per-cell must be at least 1 (got {minPatients}).");
                }

                long maxDuplicateIndex = parseResult.GetValue(maxDuplicateIndexOption);
                if (maxDuplicateIndex < 1)
                {
                    throw Failed($"--max-duplicate-index must be at least 1 (got {maxDuplicateIndex}).");
                }

                KindMap kinds = await KindMapFiles.ReadAsync(parseResult.GetValue(kindsOption)!, cancellationToken);
                FileInfo outFile = parseResult.GetValue(outOption)!;
                var options = new LearnOptions(minPatients) { MaxDuplicateIndexEntries = maxDuplicateIndex };
                await LearnAsync(parseResult.GetValue(inputOption)!, kinds, options, outFile, output, error, cancellationToken);
                return ExitCodes.Ok;
            }
            catch (CommandFailedException failure)
            {
                await error.WriteLineAsync(failure.Message);
                return failure.ExitCode;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await error.WriteLineAsync("learn was cancelled; nothing was written.");
                return ExitCodes.Error;
            }
            catch (LearnerInternalException exception)
            {
                return await InternalErrorReport.WriteAsync(error, exception);
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                // Corpus and analyzer errors carry their own location and never quote values the learner did not vet.
                await error.WriteLineAsync(exception.Message);
                return ExitCodes.Error;
            }
        });

        return command;
    }

    private static async Task LearnAsync(
        string input, KindMap kinds, LearnOptions options, FileInfo outFile, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        EffectiveModel defaultModel = ModelLoader.LoadDefault();
        var learner = new ModelLearner(kinds, options, defaultModel.Model);
        var reader = new CorpusReader();
        await foreach (CorpusRecord record in reader.ReadAsync(input, cancellationToken))
        {
            learner.Observe(record);
        }

        string read = $"{Count(reader.Files, "NDJSON file")} read, {Count(reader.IgnoredFiles, "other file")} ignored, " +
            $"{Count(reader.EmptyLines, "empty line")} skipped";
        if (reader.Records == 0)
        {
            throw Failed($"There are no records to learn from in --input ({read}).");
        }

        JsonObject exact;
        try
        {
            exact = learner.CompleteExact();
        }
        catch (InvalidOperationException exception)
        {
            throw Failed($"Could not learn the model: {exception.Message}");
        }

        JsonObject counts = exact[SectionSupport.SupportProperty]!.AsObject();
        long unresolved = (long)counts["unresolvedRecords"]!;
        if (unresolved == reader.Records)
        {
            throw Failed($"There are no records resolved to a kind: none of the {reader.Records} records matches --kinds by profile or file name.");
        }

        (JsonObject layer, IReadOnlyList<string> reconciled) = LearnedLayer.RelativeTo(defaultModel.Merged, PublishedSupport.Of(exact));
        byte[] bytes = Encoding.UTF8.GetBytes(ModelCommand.Indented(JsonNode.Parse(ModelHasher.Canonicalize(layer))!));
        EffectiveModel merged = LoadOverDefault(bytes);

        // Learning does not observe the token once the corpus is read, so a late cancellation is honoured here.
        cancellationToken.ThrowIfCancellationRequested();
        await AtomicFile.WriteAsync(outFile, bytes, "learned model", cancellationToken);

        await output.WriteLineAsync($"Read {Count(reader.Records, "record")} ({read}).");
        await output.WriteLineAsync($"{Count(reader.Records - unresolved, "record")} resolved to a kind; {unresolved} did not{ByResourceType(counts)}.");
        if (OddCounts(counts) is { Length: > 0 } odd)
        {
            await output.WriteLineAsync($"Counts of the corpus the layer leaves out, as they can be one patient's: {string.Join(", ", odd)}.");
        }

        if (ChangesOnlySupport(merged, defaultModel))
        {
            long suppressed = counts.Sum(entry => entry.Value is JsonObject section && section[SectionSupport.SuppressedCellsProperty] is { } cells ? (long)cells : 0);
            await error.WriteLineAsync(
                $"Warning: no cell met --min-patients-per-cell {options.MinPatientsPerCell} ({Count(suppressed, "cell")} suppressed); the layer changes nothing but support.");
        }
        if (reconciled.Count > 0)
        {
            await output.WriteLineAsync($"Removed from the shipped default model what the learned catalogs no longer hold: {string.Join(", ", reconciled)}.");
        }

        await output.WriteLineAsync($"Learned model layer written to {outFile.FullName}; merged over the shipped default model its hash is {merged.Hash}.");
    }

    // Reads the written bytes back as a --model file would be, so what is written is known to load and drive the engine.
    private static EffectiveModel LoadOverDefault(byte[] layer)
    {
        try
        {
            EffectiveModel merged = ModelLoader.Load([ModelLoader.ReadDefaultLayer(), ModelLoader.ReadLayer("learned", layer)]);
            ModelFiles.CreateEngine(merged, seed: 0);
            return merged;
        }
        catch (ModelValidationException exception)
        {
            throw Failed($"The learned model does not load over the shipped default model: {string.Join("; ", exception.Errors)}");
        }
    }

    // Whether the learned model equals the default but for provenance: every learned value was suppressed (the sections
    // also carry fixed structure, such as the time zone and LOS bin edges, which equal the default's).
    private static bool ChangesOnlySupport(EffectiveModel merged, EffectiveModel defaultModel)
    {
        JsonObject learned = merged.Merged;
        JsonObject original = defaultModel.Merged;
        learned.Remove(SectionSupport.SupportProperty);
        original.Remove(SectionSupport.SupportProperty);
        return JsonNode.DeepEquals(learned, original);
    }

    // The records of no kind by resource type, as a kind map lacking an entry shows.
    private static string ByResourceType(JsonObject counts)
    {
        string[] types = [.. counts["unresolvedRecordsByResourceType"]!.AsObject().Select(type => string.Create(CultureInfo.InvariantCulture, $"{type.Key} {(long)type.Value!}"))];
        return types.Length == 0 ? string.Empty : $" ({string.Join(", ", types)})";
    }

    // Every section's own nonzero counts, such as items.recordsWithoutValue.
    private static string[] OddCounts(JsonObject counts) =>
    [
        .. counts.Where(section => section.Value is JsonObject sectionCounts && sectionCounts.ContainsKey(SectionSupport.SuppressedCellsProperty))
            .SelectMany(section => section.Value!.AsObject()
                .Where(count => count.Value?.GetValueKind() == JsonValueKind.Number && PublishedSupport.IsWithheld(count.Key) && count.Key != SectionSupport.RecordsProperty && (long)count.Value != 0)
                .Select(count => string.Create(CultureInfo.InvariantCulture, $"{section.Key}.{count.Key} {(long)count.Value!}"))),
    ];

    private static string Count(long count, string noun) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? string.Empty : "s")}");

    private static CommandFailedException Failed(string message) => new(ExitCodes.Error, message);
}
