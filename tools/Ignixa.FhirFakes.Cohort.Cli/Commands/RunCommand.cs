// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Globalization;
using Ignixa.FhirFakes.Cohort.Cli.Running;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// The <c>run</c> verb: generates one shard (or a patient range) of a cohort run into a directory or sink URI.
/// </summary>
/// <remarks>
/// <para>
/// A run is defined either by options (<c>--seed</c>, <c>--patients</c>, the model layers and overlays of
/// <see cref="ModelLayerOptions"/>, split by <c>--shard</c>) or by a <c>plan.json</c> (<c>--plan</c>), which fixes all of those
/// (it carries the effective model and the overlays) and is refused with <see cref="ExitCodes.Mismatch"/> when
/// its model no longer hashes to the recorded hash or it was made for another engine version or flavor.
/// </para>
/// <para>
/// A whole run (no <c>--shard</c> or shard environment, <c>--range</c> or <c>--plan</c>; shard 0 of 1) also writes
/// its import manifest (<see cref="ImportManifestFile"/>) after its shard manifest, unless compressed or empty, since
/// <c>$import</c> takes only plain NDJSON and at least one input; a run made shard by shard gets its import manifest from
/// <c>manifest merge</c>.
/// A run is importable only while the shards its import manifest lists are unchanged: generating any shard (one whose
/// manifest is missing, or a forced one) first removes any import manifest, which a whole run then rewrites and a sharded
/// run gets again from <c>manifest merge</c>; a refused or skipped shard leaves it alone.
/// </para>
/// <para>
/// A <c>--plan</c> run copies the plan to <c>plan.json</c> at the run root (canonical bytes, so every shard writes the
/// same file) and refuses with <see cref="ExitCodes.Mismatch"/> a run root that already holds a different plan.
/// </para>
/// <para>
/// Every run also records its model, as generated, at <see cref="RunLayout.EffectiveModelFile"/> in the run root (the same
/// bytes from every shard), so <c>explain</c> needs no model flags. Like <c>plan.json</c>, an identical file is left alone and
/// a different one is refused with <see cref="ExitCodes.Mismatch"/>, even with <c>--force</c>: one run root holds one model.
/// Both files are created only if absent, the model file first, so of two shards racing to be a run root's first with
/// different models, one wins and the other is refused before writing anything; a plan run that loses <c>plan.json</c> to
/// another plan of the same model leaves at most the model file the winning run records, byte for byte.
/// </para>
/// <para>
/// A <c>--range</c> run is written as shard 0, so each range needs its own <c>--out</c>: a range run is refused when
/// <c>--out</c> already holds a different range, another shard's manifest or another shard's parts. It also writes the
/// reference resources of every facility its patients belong to, so its references resolve without the rest of the run.
/// </para>
/// <para>
/// Every shard manifest counts the faults injected into the shard's output by fault (<c>faultCounts</c>). With
/// <c>--ledger</c>, the shard also writes its fault ledger (<see cref="RunLayout.LedgerPath"/>), at most
/// <c>--ledger-cap</c> lines; <c>explain</c> recomputes one resource's faults without it.
/// </para>
/// <para>
/// Every check that can refuse a run happens before anything is written. Successful outcomes go to standard output;
/// every other outcome to standard error.
/// </para>
/// </remarks>
internal static class RunCommand
{
    internal const string ShardIndexVariable = "COHORT_SHARD_INDEX";
    internal const string ShardCountVariable = "COHORT_SHARD_COUNT";

    /// <summary>Ledger lines written per shard when <c>--ledger-cap</c> is not given.</summary>
    internal const long DefaultLedgerCap = 100_000;

    /// <param name="environment">Reads environment variables (the shard fallbacks); <see cref="Environment.GetEnvironmentVariable(string)"/> in production.</param>
    public static Command Create(Func<string, string?> environment) => Create(environment, RunSinkFactory.Create);

    /// <param name="environment">Reads environment variables (the shard fallbacks).</param>
    /// <param name="createSink">Opens the sink for <c>--out</c>; <see cref="RunSinkFactory.Create"/> in production.</param>
    internal static Command Create(Func<string, string?> environment, Func<RunLocation, IRunSink> createSink)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(createSink);

        var seedOption = new Option<ulong>("--seed") { Description = "Run seed; the same seed, model and patient index always give the same bytes", DefaultValueFactory = _ => 42 };
        var patientsOption = new Option<long>("--patients") { Description = "Patients in the whole run, split across shards by --shard", DefaultValueFactory = _ => 100 };
        var modelLayers = new ModelLayerOptions(overlays: true);
        var planOption = new Option<FileInfo?>("--plan")
        {
            Description = "A plan.json written by 'plan'; it fixes the patients, shard count, seed and model, and --shard picks the shard " +
                $"(i, or i/N where N is the plan's shard count; falls back to {ShardIndexVariable}). Refused (exit 3) if the plan's model " +
                $"no longer matches its hash or it was made for another engine version. Excludes --seed, --patients, --model, {ModelLayerOptions.CliFlagList}, " +
                $"{ModelLayerOptions.OverlayFlag} and --range",
        };
        var outOption = new Option<string>("--out") { Description = "Run directory, or a sink URI", Required = true };
        var shardOption = new Option<string?>("--shard")
        {
            Description = $"Shard to generate, as i/N (0-based); falls back to {ShardIndexVariable} and {ShardCountVariable}, else 0/1 (the whole run)",
        };
        var rangeOption = new Option<string?>("--range")
        {
            Description = "Generate patients [a, b), as a:b, with the reference resources of their facilities, written as shard 0; excludes --shard and --patients. " +
                "Give each range its own --out: a range run is refused where --out holds a different range or another shard",
        };
        var urlPrefixOption = new Option<string?>("--url-prefix")
        {
            Description = ImportManifestFile.UrlPrefixDescription + ". Whole uncompressed runs only",
        };
        var parallelismOption = new Option<int>("--parallelism") { Description = "Worker threads; never changes the output", DefaultValueFactory = _ => Environment.ProcessorCount };
        var partSizeOption = new Option<string>("--part-size") { Description = "Roll part files at the first patient past this many uncompressed bytes", DefaultValueFactory = _ => "256MB" };
        var maxPatientsOption = new Option<long>("--max-patients") { Description = "Refuse a shard with more patients than this", DefaultValueFactory = _ => 10_000 };
        var maxBytesOption = new Option<string>("--max-bytes") { Description = "Stop a shard, incomplete, before it passes this many uncompressed bytes", DefaultValueFactory = _ => "10GB" };
        var compressOption = new Option<bool>("--compress") { Description = $"Store parts gzip-compressed (.ndjson.gz); such runs get no {RunLayout.ImportManifestFile}" };
        var forceOption = new Option<bool>("--force") { Description = "Regenerate a shard even if it is already complete; a different model or plan already in the run root is still refused" };
        var ledgerOption = new Option<bool>("--ledger")
        {
            Description = "Also write the shard's fault ledger, _ledger/shard-<shard>.ledger.jsonl: one JSON line per injected fault " +
                "(kind, resource id, fault), in emission order. The shard manifest counts every fault either way. A shard already " +
                "complete without a ledger, or with one cut short below --ledger-cap, is refused (exit 2); regenerate it with --force",
        };
        var ledgerCapOption = new Option<long>("--ledger-cap")
        {
            Description = "With --ledger, write at most this many ledger lines per shard; the manifest still counts every fault",
            DefaultValueFactory = _ => DefaultLedgerCap,
        };

        var command = new Command("run", "Generate one shard of a cohort run as NDJSON parts plus a shard manifest");
        command.Options.Add(seedOption);
        command.Options.Add(patientsOption);
        modelLayers.AddTo(command);
        command.Options.Add(planOption);
        command.Options.Add(outOption);
        command.Options.Add(shardOption);
        command.Options.Add(rangeOption);
        command.Options.Add(urlPrefixOption);
        command.Options.Add(parallelismOption);
        command.Options.Add(partSizeOption);
        command.Options.Add(maxPatientsOption);
        command.Options.Add(maxBytesOption);
        command.Options.Add(compressOption);
        command.Options.Add(forceOption);
        command.Options.Add(ledgerOption);
        command.Options.Add(ledgerCapOption);

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            TextWriter error = parseResult.InvocationConfiguration.Error;
            try
            {
                var arguments = new RunArguments(
                    parseResult.GetValue(seedOption),
                    SeedGiven: parseResult.GetResult(seedOption) is { Implicit: false },
                    parseResult.GetValue(patientsOption),
                    PatientsGiven: parseResult.GetResult(patientsOption) is { Implicit: false },
                    modelLayers.ModelFile(parseResult),
                    modelLayers.CliLayer(parseResult),
                    modelLayers.Overlays(parseResult),
                    parseResult.GetValue(planOption),
                    parseResult.GetValue(outOption)!,
                    parseResult.GetValue(shardOption),
                    parseResult.GetValue(rangeOption),
                    parseResult.GetValue(urlPrefixOption),
                    parseResult.GetValue(parallelismOption),
                    parseResult.GetValue(partSizeOption)!,
                    parseResult.GetValue(maxPatientsOption),
                    parseResult.GetValue(maxBytesOption)!,
                    parseResult.GetValue(compressOption),
                    parseResult.GetValue(forceOption),
                    parseResult.GetValue(ledgerOption),
                    parseResult.GetValue(ledgerCapOption),
                    LedgerCapGiven: parseResult.GetResult(ledgerCapOption) is { Implicit: false });
                return await ExecuteAsync(arguments, environment, createSink, parseResult.InvocationConfiguration.Output, error, cancellationToken);
            }
            catch (CommandFailedException failure)
            {
                await error.WriteLineAsync(failure.Message);
                return failure.ExitCode;
            }
        });

        return command;
    }

    private static async Task<int> ExecuteAsync(
        RunArguments arguments,
        Func<string, string?> environment,
        Func<RunLocation, IRunSink> createSink,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        (OverlaySelector model, ulong seed, ShardSelection shard, RunPlan? plan) = arguments.Plan is { } planFile
            ? await FromPlanAsync(arguments, planFile, environment, cancellationToken)
            : await FromOptionsAsync(arguments, environment, cancellationToken);

        RunOptions options = Failing(() => new RunOptions(
            shard.Index,
            shard.First,
            shard.End,
            Positive(arguments.Parallelism, "--parallelism"),
            Positive(ByteSize.Parse(arguments.PartSize), "--part-size"),
            NonNegative(arguments.MaxPatients, "--max-patients"),
            ByteSize.Parse(arguments.MaxBytes),
            arguments.Compress,
            arguments.Force,
            LedgerCap(arguments),
            selfContained: shard.IsRange));
        if (arguments.UrlPrefix is { } urlPrefix && (!shard.IsWholeRun || arguments.Compress))
        {
            throw new CommandFailedException(
                ExitCodes.Error,
                $"--url-prefix applies only to an uncompressed whole run (no --shard, --range or --plan), the only kind that writes the {RunLayout.ImportManifestFile} that uses it.");
        }

        if (arguments.UrlPrefix is { } prefix)
        {
            ImportManifestFile.RequireUrlPrefix(prefix);
        }

        RunLocation location;
        IRunSink sink;
        try
        {
            location = RunLocation.Parse(arguments.Out, Environment.CurrentDirectory);
            sink = createSink(location);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            throw new CommandFailedException(ExitCodes.Error, $"Invalid --out: {exception.Message}");
        }

        var runner = new ShardRunner(sink, ModelFiles.CreateEngine(model, seed), options, output, error);
        try
        {
            // Every check that can refuse or skip the shard, before anything is written or deleted.
            if (shard.IsRange)
            {
                await RefuseOtherRangesAsync(sink, options, cancellationToken);
            }

            byte[]? modelToWrite = await RunFileToWriteAsync(sink, RunLayout.EffectiveModelFile, RunModelFile.Serialize(model), "model", cancellationToken);
            byte[]? planToWrite = plan is null
                ? null
                : await RunFileToWriteAsync(sink, RunLayout.PlanFile, RunPlanJson.Serialize(plan), "plan", cancellationToken);
            ShardPreflight preflight = await runner.PreflightAsync(cancellationToken);
            if (preflight is ShardPreflight.Refused)
            {
                return ExitCodes.Refused;
            }

            if (preflight is ShardPreflight.Mismatch)
            {
                return ExitCodes.Mismatch;
            }

            // Side effects from here on. The run-root files are created only if absent, the model file first: it is the
            // identity every shard of a run shares, so a run that loses it to a different model is refused before it writes
            // anything, and plan.json can then be contested only by runs of the same model. A run that loses plan.json
            // leaves at most a model file byte for byte equal to the one the winning run records.
            if (modelToWrite is not null)
            {
                await CreateRunFileAsync(sink, RunLayout.EffectiveModelFile, modelToWrite, "model", cancellationToken);
            }

            if (planToWrite is not null)
            {
                await CreateRunFileAsync(sink, RunLayout.PlanFile, planToWrite, "plan", cancellationToken);
            }

            int exit = ExitCodes.Ok;
            if (preflight is ShardPreflight.Generate)
            {
                // First, so a run is importable only while every shard manifest its import manifest was made from exists:
                // regenerating any shard invalidates it ('manifest merge', or a whole run, writes it again).
                await ImportManifestFile.DeleteAsync(sink, cancellationToken);
                exit = await runner.GenerateShardAsync(cancellationToken);
            }

            if (exit == ExitCodes.Ok && shard.IsWholeRun)
            {
                await WriteImportManifestAsync(sink, arguments.UrlPrefix ?? ImportManifestFile.DefaultUrlPrefix(location), output, error, cancellationToken);
            }

            return exit;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await error.WriteLineAsync($"Cancelled; shard {options.ShardIndex} is incomplete (no manifest). Rerun to regenerate it.");
            return ExitCodes.Error;
        }
        catch (Exception exception) when (IsStorageFailure(exception))
        {
            await error.WriteLineAsync($"Shard {options.ShardIndex} failed and is incomplete (no manifest): {exception.Message}");
            return ExitCodes.Error;
        }
    }

    /// <summary>
    /// Writes a whole run's import manifest once its shard is complete. A failure here leaves the shard complete, so it is
    /// reported as such (with <see cref="ExitCodes.Error"/>), not as a failed shard.
    /// </summary>
    /// <exception cref="CommandFailedException">With <see cref="ExitCodes.Error"/> when the import manifest cannot be written.</exception>
    private static async Task WriteImportManifestAsync(IRunSink sink, string urlPrefix, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        const string Rerun = "Rerun the same command to write it; the complete shard is skipped.";
        try
        {
            ShardManifest manifest = ShardManifestJson.Parse(await sink.ReadSmallFileAsync(RunLayout.ManifestPath(0), cancellationToken));
            await ImportManifestFile.WriteAsync(sink, [manifest], urlPrefix, output, error, ImportManifestFile.MaxInputsPerFile, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new CommandFailedException(
                ExitCodes.Error,
                $"Cancelled after shard 0 completed ({RunLayout.ManifestPath(0)}); {RunLayout.ImportManifestFile} was not written. {Rerun}");
        }
        catch (Exception exception) when (IsStorageFailure(exception))
        {
            throw new CommandFailedException(
                ExitCodes.Error,
                $"Shard 0 is complete ({RunLayout.ManifestPath(0)}), but writing {RunLayout.ImportManifestFile} failed: {exception.Message} {Rerun}");
        }
    }

    private static async Task<(OverlaySelector Model, ulong Seed, ShardSelection Shard, RunPlan? Plan)> FromOptionsAsync(
        RunArguments arguments,
        Func<string, string?> environment,
        CancellationToken cancellationToken)
    {
        ShardSelection shard = Failing(() => ResolveShard(arguments, environment));
        return (await ModelFiles.LoadRunAsync(arguments.Model, arguments.CliLayer, arguments.Overlays, cancellationToken), arguments.Seed, shard, null);
    }

    /// <summary>
    /// Reads and verifies <paramref name="planFile"/>, then resolves the shard it is asked for.
    /// </summary>
    /// <exception cref="CommandFailedException"><see cref="ExitCodes.Mismatch"/> when the plan disagrees with this engine
    /// or its own hash; <see cref="ExitCodes.Error"/> when it cannot be read or is combined with options it fixes.</exception>
    private static async Task<(OverlaySelector Model, ulong Seed, ShardSelection Shard, RunPlan? Plan)> FromPlanAsync(
        RunArguments arguments,
        FileInfo planFile,
        Func<string, string?> environment,
        CancellationToken cancellationToken)
    {
        if (arguments.SeedGiven || arguments.PatientsGiven || arguments.Model is not null || arguments.CliLayer is not null || arguments.Overlays.Count > 0
            || arguments.Range is not null)
        {
            throw new CommandFailedException(
                ExitCodes.Error,
                $"--plan fixes the run's seed, patients, effective model, overlays and shard split; it cannot be combined with --seed, --patients, --model, " +
                $"{ModelLayerOptions.CliFlagList}, {ModelLayerOptions.OverlayFlag} or --range. Give those to 'plan' instead.");
        }

        RunPlan plan;
        try
        {
            plan = RunPlanJson.Parse(await File.ReadAllBytesAsync(planFile.FullName, cancellationToken));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException)
        {
            throw new CommandFailedException(ExitCodes.Error, $"Could not read the plan {planFile.FullName}: {exception.Message}");
        }

        string hash = OverlaySelector.RunHash(plan.EffectiveModel, plan.Overlays, plan.OverlayTail);
        if (!string.Equals(hash, plan.ModelHash, StringComparison.Ordinal))
        {
            throw Mismatch(
                planFile,
                $"its effective model and overlays hash to {hash}, not the recorded model hash {plan.ModelHash}; it was edited after planning. Re-plan instead of editing the plan");
        }

        if (plan.EngineVersion != CohortInfo.EngineVersion)
        {
            throw Mismatch(planFile, $"it was made for engine version {plan.EngineVersion}, but this is engine version {CohortInfo.EngineVersion}, whose output differs. Re-plan, or run the version it was made for");
        }

        if (!string.Equals(plan.Flavor, CohortInfo.FlavorName, StringComparison.Ordinal))
        {
            throw Mismatch(planFile, $"it is for flavor '{plan.Flavor}', but this engine generates only '{CohortInfo.FlavorName}'");
        }

        int index = Failing(() => ResolvePlanShard(arguments.Shard, plan.Shards, environment));
        OverlaySelector model = ModelFiles.LoadPlan(plan);
        if (!string.Equals(model.Hash, plan.ModelHash, StringComparison.Ordinal))
        {
            // Only a model that is not in merged form (for example, one holding nulls) loads to a different hash.
            throw Mismatch(planFile, $"its effective model loads to model hash {model.Hash}, not the recorded {plan.ModelHash}. Re-plan instead of editing the plan");
        }

        (long first, long end) = ShardMath.Range(plan.Patients, plan.Shards, index);
        return (model, plan.Seed, new ShardSelection(index, first, end, IsRange: false, IsWholeRun: false), plan);
    }

    /// <summary>
    /// Resolves the shard and its patient range from, in order: <c>--range</c> (shard 0), <c>--shard</c>, the shard
    /// environment variables, or the whole run as shard 0 of 1.
    /// </summary>
    /// <exception cref="FormatException">The values are malformed, out of range or conflict.</exception>
    private static ShardSelection ResolveShard(RunArguments arguments, Func<string, string?> environment)
    {
        if (arguments.Patients < 0)
        {
            throw new FormatException($"--patients must not be negative (got {arguments.Patients}).");
        }

        if (arguments.Range is { } range)
        {
            if (arguments.Shard is not null || arguments.PatientsGiven)
            {
                throw new FormatException("--range cannot be combined with --shard or --patients.");
            }

            (long rangeFirst, long rangeEnd) = ParseRange(range);
            return new ShardSelection(0, rangeFirst, rangeEnd, IsRange: true, IsWholeRun: false);
        }

        (int index, int count) = arguments.Shard is { } shard ? ParseShard(shard, "--shard") : ShardFromEnvironment(environment) ?? (0, 1);
        (long first, long end) = ShardMath.Range(arguments.Patients, count, index);
        return new ShardSelection(index, first, end, IsRange: false, IsWholeRun: count == 1);
    }

    /// <summary>
    /// Resolves a plan's shard index from <c>--shard</c> (<c>i</c> or <c>i/N</c>) or <see cref="ShardIndexVariable"/>
    /// (with <see cref="ShardCountVariable"/> optional); a count, when given, must equal the plan's.
    /// </summary>
    /// <exception cref="FormatException">No index is given, or it is malformed, out of range or disagrees with the plan.</exception>
    private static int ResolvePlanShard(string? shard, int planShards, Func<string, string?> environment)
    {
        string source = shard is null ? ShardIndexVariable : "--shard";
        string text = shard ?? environment(ShardIndexVariable)
            ?? throw new FormatException($"--plan needs --shard i (or {ShardIndexVariable}) to pick one of the plan's {planShards} shards.");
        if (shard is null && environment(ShardCountVariable) is { } count)
        {
            text = $"{text}/{count}";
        }

        (int index, int given) = ParseShard(text.Contains('/') ? text : $"{text}/{planShards}", source);
        if (given != planShards)
        {
            throw new FormatException($"{source} gives {given} shards, but the plan has {planShards}.");
        }

        return index;
    }

    private static (int Index, int Count)? ShardFromEnvironment(Func<string, string?> environment)
    {
        string? index = environment(ShardIndexVariable);
        string? count = environment(ShardCountVariable);
        if (index is null && count is null)
        {
            return null;
        }

        if (index is null || count is null)
        {
            throw new FormatException($"Set both {ShardIndexVariable} and {ShardCountVariable}, or neither.");
        }

        return ParseShard($"{index}/{count}", $"{ShardIndexVariable}/{ShardCountVariable}");
    }

    private static (int Index, int Count) ParseShard(string text, string source)
    {
        string[] parts = text.Split('/');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int count)
            || count < 1
            || index >= count)
        {
            throw new FormatException($"{source} must be i/N with 0 <= i < N (got '{text}').");
        }

        return (index, count);
    }

    private static (long First, long End) ParseRange(string text)
    {
        string[] parts = text.Split(':');
        if (parts.Length != 2
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long first)
            || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long end)
            || end < first)
        {
            throw new FormatException($"--range must be a:b with 0 <= a <= b (got '{text}').");
        }

        return (first, end);
    }

    /// <summary>
    /// A range run writes shard 0, so it must not share <c>--out</c> with a different range or any other shard: refuses
    /// (even with <c>--force</c>) when shard 0's manifest covers another range or cannot be read (so may cover one), or
    /// another shard's manifest or parts exist. Shard 0 parts without a manifest are an incomplete earlier attempt that the
    /// run replaces.
    /// </summary>
    /// <exception cref="CommandFailedException">With <see cref="ExitCodes.Mismatch"/>; nothing has been written.</exception>
    private static async Task RefuseOtherRangesAsync(IRunSink sink, RunOptions options, CancellationToken cancellationToken)
    {
        const string Advice = "a --range run is written as shard 0, so give each range its own --out";
        string ownManifest = RunLayout.ManifestPath(0);
        if (await sink.ExistsAsync(ownManifest, cancellationToken))
        {
            ShardManifest existing;
            try
            {
                existing = ShardManifestJson.Parse(await sink.ReadSmallFileAsync(ownManifest, cancellationToken));
            }
            catch (FormatException exception)
            {
                // Which range it covers cannot be told, so --force must not overwrite it either.
                throw new CommandFailedException(
                    ExitCodes.Mismatch,
                    $"--out holds an unreadable {ownManifest} ({exception.Message}), so it may cover another range; {Advice}, or remove it (--force does not apply).");
            }

            if ((existing.FirstPatient, existing.EndPatient) != (options.FirstPatient, options.EndPatient))
            {
                throw new CommandFailedException(
                    ExitCodes.Mismatch,
                    $"--out already holds patients [{existing.FirstPatient}, {existing.EndPatient}), not [{options.FirstPatient}, {options.EndPatient}); {Advice} (--force does not apply).");
            }
        }

        foreach (string manifest in await sink.ListAsync(RunLayout.ManifestPrefix, cancellationToken))
        {
            if (!string.Equals(manifest, ownManifest, StringComparison.Ordinal))
            {
                throw new CommandFailedException(ExitCodes.Mismatch, $"--out already holds another shard's manifest ({manifest}); {Advice}.");
            }
        }

        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            string ownParts = RunLayout.PartPrefix(info.Kind, 0);
            foreach (string part in await sink.ListAsync(RunLayout.KindPrefix(info.Kind), cancellationToken))
            {
                if (!part.StartsWith(ownParts, StringComparison.Ordinal))
                {
                    throw new CommandFailedException(ExitCodes.Mismatch, $"--out already holds another shard's part ({part}); {Advice}.");
                }
            }
        }
    }

    /// <summary>
    /// Returns <paramref name="content"/> to record at the run-root file <paramref name="path"/> (canonical bytes that every
    /// shard of a run writes alike), or null when the run root already holds them, so an identical file is left alone. Reads only.
    /// </summary>
    /// <param name="what">What the file records, for the refusal: <c>plan</c> or <c>model</c>.</param>
    /// <exception cref="CommandFailedException">With <see cref="ExitCodes.Mismatch"/> when the run root holds a different file.</exception>
    private static async Task<byte[]?> RunFileToWriteAsync(IRunSink sink, string path, byte[] content, string what, CancellationToken cancellationToken)
    {
        if (!await sink.ExistsAsync(path, cancellationToken))
        {
            return content;
        }

        await RequireSameRunFileAsync(sink, path, content, what, cancellationToken);
        return null;
    }

    /// <summary>
    /// Records <paramref name="content"/> at the run-root file <paramref name="path"/> if no file is there yet, atomically, so
    /// two shards racing to be the run's first cannot both pass <see cref="RunFileToWriteAsync"/> and then each write their
    /// own: the one that loses finds the winner's file and goes on only if it is identical.
    /// </summary>
    /// <exception cref="CommandFailedException">With <see cref="ExitCodes.Mismatch"/> when another run's file won.</exception>
    private static async Task CreateRunFileAsync(IRunSink sink, string path, byte[] content, string what, CancellationToken cancellationToken)
    {
        if (!await sink.TryCreateSmallFileAsync(path, content, cancellationToken))
        {
            await RequireSameRunFileAsync(sink, path, content, what, cancellationToken);
        }
    }

    private static async Task RequireSameRunFileAsync(IRunSink sink, string path, byte[] content, string what, CancellationToken cancellationToken)
    {
        if (!(await sink.ReadSmallFileAsync(path, cancellationToken)).AsSpan().SequenceEqual(content))
        {
            throw new CommandFailedException(
                ExitCodes.Mismatch,
                $"--out already holds a different {path}; every shard of a run must use the same {what} (--force does not apply). " +
                "Use another --out, or remove the old run first. Nothing was written.");
        }
    }

    /// <summary>
    /// A failure of the run's storage: an I/O or access failure, or a sink's <see cref="AggregateException"/> of a write and
    /// its cleanup failing together (nothing in it but such failures and cancellation).
    /// </summary>
    private static bool IsStorageFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException
        || (exception is AggregateException aggregate
            && aggregate.Flatten().InnerExceptions.All(inner => inner is IOException or UnauthorizedAccessException or OperationCanceledException));

    private static CommandFailedException Mismatch(FileInfo planFile, string reason) =>
        new(ExitCodes.Mismatch, $"Refusing plan {planFile.FullName}: {reason}. Nothing was written.");

    /// <summary>Runs <paramref name="parse"/>, reporting a <see cref="FormatException"/> as an argument error.</summary>
    private static T Failing<T>(Func<T> parse)
    {
        try
        {
            return parse();
        }
        catch (FormatException exception)
        {
            throw new CommandFailedException(ExitCodes.Error, exception.Message);
        }
    }

    private static T Positive<T>(T value, string option)
        where T : System.Numerics.INumber<T> =>
        value > T.Zero ? value : throw new FormatException($"{option} must be positive (got {value}).");

    /// <summary>The ledger line cap to run with, or null without <c>--ledger</c>.</summary>
    /// <exception cref="FormatException"><c>--ledger-cap</c> is negative, or given without <c>--ledger</c>.</exception>
    private static long? LedgerCap(RunArguments arguments) =>
        arguments.Ledger ? NonNegative(arguments.LedgerCap, "--ledger-cap")
        : arguments.LedgerCapGiven ? throw new FormatException("--ledger-cap applies only with --ledger.")
        : null;

    private static long NonNegative(long value, string option) =>
        value >= 0 ? value : throw new FormatException($"{option} must not be negative (got {value}).");

    /// <summary>The option values of one <c>run</c> invocation; <c>*Given</c> is true when set on the command line.</summary>
    private sealed record RunArguments(
        ulong Seed,
        bool SeedGiven,
        long Patients,
        bool PatientsGiven,
        FileInfo? Model,
        ModelLayer? CliLayer,
        IReadOnlyList<string> Overlays,
        FileInfo? Plan,
        string Out,
        string? Shard,
        string? Range,
        string? UrlPrefix,
        int Parallelism,
        string PartSize,
        long MaxPatients,
        string MaxBytes,
        bool Compress,
        bool Force,
        bool Ledger,
        long LedgerCap,
        bool LedgerCapGiven);

    /// <summary>The shard to generate and its patients <c>[First, End)</c>; a whole run is shard 0 of 1 from options.</summary>
    private sealed record ShardSelection(int Index, long First, long End, bool IsRange, bool IsWholeRun);
}
