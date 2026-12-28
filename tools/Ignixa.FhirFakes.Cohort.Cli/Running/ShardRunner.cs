// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Operations;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Cli.Running;

/// <summary>
/// Generates one shard into a sink, atomically and resumably: parts commit only when whole, the shard manifest is
/// written last, and a shard is complete if and only if its manifest exists. The bytes written depend only on the
/// engine's model and seed and on the shard's range, part size and compression, never on parallelism or timing.
/// </summary>
/// <remarks>
/// <para>
/// Pipeline: <see cref="RunOptions.Parallelism"/> workers (capped at the patient count) each own an engine and
/// generate a fixed stride of patients (worker <c>w</c> takes patients <c>w, w + P, w + 2P, ...</c>) into private
/// <see cref="InMemoryResourceWriter"/>s, each feeding its own bounded channel. A single committer reads the channels
/// round-robin, so it receives patients strictly in patient order, and writes them through a <see cref="PartRoller"/>.
/// At most <c>P × <see cref="PatientsBufferedPerWorker"/></c> generated patients wait in memory; a slow (heavy) patient
/// stalls only until the other workers' channels fill.
/// </para>
/// <para>
/// Reference resources: the shard <c>[a, b)</c> owns facility <c>f</c> if and only if <c>a ≤ f · patientsPerFacility &lt; b</c>,
/// that is, when it holds the facility's first patient. That patient's writer carries the facility's Organization,
/// Locations and medication catalog ahead of the patient's own resources, so the facility counts towards the shard's
/// bytes, caps and manifest totals like any patient, and concatenating shards per type in shard order still equals the
/// single run. A <see cref="RunOptions.SelfContained"/> range also carries, with its first patient, the facility that patient
/// belongs to when the facility began before the range.
/// </para>
/// <para>
/// Faults: each worker records the faults of every patient it generates (only those of resources actually written, so
/// none of what the heavy-tail cap drops) and hands them to the committer with the patient. The committer counts them
/// into the manifest's <see cref="ShardManifest.FaultCounts"/>, always and exactly, and, with
/// <see cref="RunOptions.LedgerCap"/>, appends them to the shard's ledger in patient order, stopping at the cap while the
/// counts go on. The ledger is committed after the parts and before the manifest, and a regenerated shard first removes
/// its old ledger, so a ledger beside a manifest always describes that manifest's output.
/// </para>
/// <para>
/// Outcomes: a shard above <see cref="RunOptions.MaxPatients"/> is refused before anything is touched. A patient that
/// would take the shard past <see cref="RunOptions.MaxBytes"/> stops it: open parts and the open ledger are discarded, no
/// manifest is written, and parts already rolled stay behind until a rerun overwrites them. Cancellation and failures likewise
/// discard open parts, write no manifest and propagate; a killed process also leaves the temp files of its open parts. A
/// rerun regenerates an incomplete shard from scratch: it first deletes that shard's temp files, and at the end that shard's
/// leftover parts that it did not rewrite. Other shards' files are never touched, since they may be running.
/// </para>
/// <para>
/// Skipping: a complete shard is skipped only when it is the shard asked for, every part its manifest lists exists (and, when
/// uncompressed, has the recorded length; contents are not hashed), and its ledger holds what <see cref="RunOptions.LedgerCap"/>
/// allows. The part size is not recorded, so it is not compared.
/// </para>
/// </remarks>
/// <param name="sink">Where the shard is written.</param>
/// <param name="engine">Generates patients; used by the first worker, and its model, overlays and options build the others' engines.</param>
/// <param name="options">The shard and its limits.</param>
/// <param name="output">Receives the line for a successful outcome (written, or skipped as already complete).</param>
/// <param name="error">Receives the line for any other outcome (refused, stopped, or a mismatched existing shard).</param>
internal sealed class ShardRunner(IRunSink sink, CohortEngine engine, RunOptions options, TextWriter output, TextWriter error)
{
    private const int PatientsBufferedPerWorker = 2;

    /// <summary>
    /// Runs the shard and returns <see cref="ExitCodes.Ok"/> (written, or already complete and skipped),
    /// <see cref="ExitCodes.Refused"/> (a cap) or <see cref="ExitCodes.Mismatch"/> (a complete shard with a different
    /// identity exists and <see cref="RunOptions.Force"/> is off): <see cref="PreflightAsync"/>, then, when it says so,
    /// <see cref="GenerateShardAsync"/>.
    /// </summary>
    /// <exception cref="OperationCanceledException">Cancelled; the shard is left incomplete.</exception>
    public async Task<int> RunAsync(CancellationToken cancellationToken) =>
        await PreflightAsync(cancellationToken) switch
        {
            ShardPreflight.Generate => await GenerateShardAsync(cancellationToken),
            ShardPreflight.AlreadyComplete => ExitCodes.Ok,
            ShardPreflight.Refused => ExitCodes.Refused,
            _ => ExitCodes.Mismatch,
        };

    /// <summary>
    /// Makes every decision that can refuse or skip the shard, without writing or deleting anything: refuses a shard
    /// above <see cref="RunOptions.MaxPatients"/>, then, when a shard manifest exists and the run is not forced, skips the
    /// same shard (or refuses it when a ledger is asked for that it lacks or cut short) or refuses a different or damaged one.
    /// Every outcome but
    /// <see cref="ShardPreflight.Generate"/> writes its line.
    /// </summary>
    public async Task<ShardPreflight> PreflightAsync(CancellationToken cancellationToken)
    {
        int shard = options.ShardIndex;
        if (options.Patients > options.MaxPatients)
        {
            await error.WriteLineAsync(
                $"Refusing shard {shard}: {options.Patients} patients exceed --max-patients {options.MaxPatients}. Nothing was written.");
            return ShardPreflight.Refused;
        }

        string manifestPath = RunLayout.ManifestPath(shard);
        if (!options.Force && await sink.ExistsAsync(manifestPath, cancellationToken))
        {
            return await CheckCompleteShardAsync(manifestPath, cancellationToken);
        }

        return ShardPreflight.Generate;
    }

    /// <summary>
    /// Generates the shard after <see cref="PreflightAsync"/> returned <see cref="ShardPreflight.Generate"/>: deletes a
    /// forced shard's old manifest, then writes every part and the new manifest. Returns <see cref="ExitCodes.Ok"/>, or
    /// <see cref="ExitCodes.Refused"/> when stopped by <see cref="RunOptions.MaxBytes"/>.
    /// </summary>
    /// <exception cref="OperationCanceledException">Cancelled; the shard is left incomplete.</exception>
    public async Task<int> GenerateShardAsync(CancellationToken cancellationToken)
    {
        int shard = options.ShardIndex;
        string manifestPath = RunLayout.ManifestPath(shard);

        // First, so the old manifest never vouches for parts this run is about to replace; then the old ledger, which
        // describes the old output and must not outlive it (this run may write none, or a different one).
        await sink.DeleteAsync(manifestPath, cancellationToken);
        await sink.DeleteAsync(RunLayout.LedgerPath(shard), cancellationToken);
        await DeleteOwnTempFilesAsync(cancellationToken);

        if (await GenerateAsync(cancellationToken) is not { } generated)
        {
            return ExitCodes.Refused;
        }

        ShardManifest manifest = generated.Manifest;
        await sink.WriteSmallFileAsync(manifestPath, ShardManifestJson.Serialize(manifest), cancellationToken);
        long faults = manifest.FaultCounts.Values.Sum();
        await output.WriteLineAsync(
            $"Shard {shard}: patients [{manifest.FirstPatient}, {manifest.EndPatient}) wrote " +
            $"{manifest.Kinds.Values.Sum(k => k.Resources)} resources, {manifest.Kinds.Values.Sum(k => k.Bytes)} bytes " +
            $"in {manifest.Parts.Count} parts with {faults} injected faults" +
            (manifest.Truncations > 0 ? $"; the heavy-tail cap dropped {manifest.Truncations} resources" : string.Empty) +
            (generated.LedgerLines is { } lines ? $"; {DescribeLedger(lines, faults)}" : string.Empty) +
            ".");
        return ExitCodes.Ok;
    }

    private static async ValueTask<GeneratedPatient> ReadAsync(ChannelReader<GeneratedPatient> reader, CancellationToken cancellationToken)
    {
        try
        {
            return await reader.ReadAsync(cancellationToken);
        }
        catch (ChannelClosedException closed) when (closed.InnerException is { } failure)
        {
            ExceptionDispatchInfo.Throw(failure);
            throw new UnreachableException();
        }
    }

    private string DescribeLedger(long lines, long faults) =>
        lines < faults
            ? $"{RunLayout.LedgerPath(options.ShardIndex)} lists the first {lines} (stopped at --ledger-cap {options.LedgerCap}; the manifest counts all {faults})"
            : $"{RunLayout.LedgerPath(options.ShardIndex)} lists all {lines}";

    private async Task<ShardPreflight> CheckCompleteShardAsync(string manifestPath, CancellationToken cancellationToken)
    {
        ShardManifest? existing;
        string? difference;
        try
        {
            existing = ShardManifestJson.Parse(await sink.ReadSmallFileAsync(manifestPath, cancellationToken));
            difference = Describe(existing);
        }
        catch (FormatException exception)
        {
            existing = null;
            difference = $"is unreadable ({exception.Message})";
        }

        if (existing is not null && difference is null)
        {
            if (await DamagedPart.FindAsync(sink, existing, cancellationToken) is { } damaged)
            {
                difference = $"lists {damaged.Describe()}";
            }
            else if (options.LedgerCap is { } cap && await DescribeLedgerShortfallAsync(existing, cap, cancellationToken) is { } shortfall)
            {
                // A skipped shard would leave --ledger silently unhonoured, so the user must regenerate it to get one.
                await error.WriteLineAsync($"Refusing shard {options.ShardIndex}: it is already complete ({manifestPath}) but {shortfall}. Nothing was written.");
                return ShardPreflight.Refused;
            }
            else
            {
                await output.WriteLineAsync(
                    $"Shard {options.ShardIndex} is already complete ({manifestPath}); skipping. Its --part-size is not compared. Use --force to regenerate it.");
                return ShardPreflight.AlreadyComplete;
            }
        }

        await error.WriteLineAsync($"Shard {options.ShardIndex}'s existing manifest {manifestPath} {difference}; refusing to overwrite it. Use --force to regenerate the shard.");
        return ShardPreflight.Mismatch;
    }

    /// <summary>
    /// Says how the ledger of the complete shard <paramref name="existing"/> falls short of a run with <paramref name="cap"/>, and
    /// what to do about it: there is none, or it was cut short below what the cap allows. Null when it does not.
    /// </summary>
    private async Task<string?> DescribeLedgerShortfallAsync(ShardManifest existing, long cap, CancellationToken cancellationToken)
    {
        string path = RunLayout.LedgerPath(options.ShardIndex);
        if (!await sink.ExistsAsync(path, cancellationToken))
        {
            return "was written without a fault ledger, so --ledger cannot be honoured. " +
                "Rerun with --force (or delete the shard's manifest) to regenerate it with a ledger, or drop --ledger";
        }

        long faults = existing.FaultCounts.Values.Sum();
        long wanted = Math.Min(faults, cap);
        long lines = await CountLinesAsync(path, wanted, cancellationToken);
        return lines >= wanted
            ? null
            : $"its fault ledger {path} was cut short at {lines} of {faults} faults, so --ledger-cap {cap} cannot be honoured. " +
                $"Rerun with --force to regenerate it, or lower --ledger-cap to {lines}";
    }

    /// <summary>Counts the lines of the file at <paramref name="path"/>, stopping once there are at least <paramref name="enough"/>.</summary>
    private async Task<long> CountLinesAsync(string path, long enough, CancellationToken cancellationToken)
    {
        await using Stream file = await sink.OpenReadAsync(path, cancellationToken);
        byte[] buffer = new byte[64 * 1024];
        long lines = 0;
        int read;
        while (lines < enough && (read = await file.ReadAsync(buffer, cancellationToken)) > 0)
        {
            lines += buffer.AsSpan(0, read).Count((byte)'\n');
        }

        return lines;
    }

    /// <summary>Describes how <paramref name="existing"/> differs from the requested shard, or null when it is the same shard.</summary>
    private string? Describe(ShardManifest existing)
    {
        if ((existing.ShardIndex, existing.FirstPatient, existing.EndPatient) != (options.ShardIndex, options.FirstPatient, options.EndPatient))
        {
            return $"covers shard {existing.ShardIndex} patients [{existing.FirstPatient}, {existing.EndPatient}), " +
                $"not shard {options.ShardIndex} patients [{options.FirstPatient}, {options.EndPatient})";
        }

        if (existing.Seed != engine.Options.Seed)
        {
            return $"has seed {existing.Seed}, not {engine.Options.Seed}";
        }

        if (!string.Equals(existing.ModelHash, engine.ModelHash, StringComparison.Ordinal))
        {
            return $"has model hash {existing.ModelHash}, not {engine.ModelHash}";
        }

        if (existing.EngineVersion != CohortInfo.EngineVersion)
        {
            return $"was written by engine version {existing.EngineVersion}, not {CohortInfo.EngineVersion}";
        }

        if (existing.Compressed != options.Compress)
        {
            return existing.Compressed ? "is compressed but --compress is off" : "is uncompressed but --compress is on";
        }

        return null;
    }

    /// <summary>
    /// Generates and commits every part and, when asked for, the ledger; returns the manifest to write and the ledger's
    /// line count, or null when stopped by --max-bytes. A failure propagates as it happened: discarding the unfinished parts
    /// and ledger afterwards never replaces it, and a failure doing so is reported on standard error instead.
    /// </summary>
    private async Task<GeneratedShard?> GenerateAsync(CancellationToken cancellationToken)
    {
        var roller = new PartRoller(sink, options.ShardIndex, options.PartSize, options.Compress, error);
        LedgerWriter? ledger = null;
        GeneratedShard? generated;
        string discarding = $"Discarding shard {options.ShardIndex}'s unfinished output";
        try
        {
            if (options.LedgerCap is { } cap)
            {
                ledger = await LedgerWriter.BeginAsync(sink, options.ShardIndex, cap, cancellationToken);
            }

            generated = await GenerateAsync(roller, ledger, cancellationToken);
        }
        catch (Exception)
        {
            await Cleanup.DisposeAfterFailureAsync(error, discarding, ledger, roller);
            throw;
        }

        await Cleanup.DisposeAllAsync(error, discarding, ledger, roller);
        return generated;
    }

    private async Task<GeneratedShard?> GenerateAsync(PartRoller roller, LedgerWriter? ledger, CancellationToken cancellationToken)
    {
        var faults = new FaultCounter();
        int workerCount = (int)Math.Min(options.Parallelism, options.Patients);
        Channel<GeneratedPatient>[] channels = Enumerable.Range(0, workerCount)
            .Select(_ => Channel.CreateBounded<GeneratedPatient>(new BoundedChannelOptions(PatientsBufferedPerWorker)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
            }))
            .ToArray();

        using var stopWorkers = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task[] workers = channels
            .Select((channel, worker) => Task.Run(() => ProduceAsync(worker, workerCount, channel.Writer, stopWorkers.Token), CancellationToken.None))
            .ToArray();
        try
        {
            long written = 0;
            long truncations = 0;
            for (long i = 0; i < options.Patients; i++)
            {
                (InMemoryResourceWriter patient, long truncated, FaultRecorder patientFaults) = await ReadAsync(channels[i % workerCount].Reader, cancellationToken);
                long length = PartRoller.NdjsonLength(patient);
                if (written + length > options.MaxBytes)
                {
                    await error.WriteLineAsync(
                        $"Stopped shard {options.ShardIndex} before patient {options.FirstPatient + i}: its {length} bytes would take the shard " +
                        $"past --max-bytes {options.MaxBytes} ({written} bytes written). The shard is incomplete (no manifest); " +
                        "rerun with a larger --max-bytes to regenerate it.");
                    return null;
                }

                await roller.AppendPatientAsync(patient, cancellationToken);
                written += length;
                truncations += truncated;

                // Counted here, in patient order, so the counts and the ledger cover exactly the resources written.
                foreach ((ResourceKind kind, string resourceId, FaultKind fault) in patientFaults.Records)
                {
                    faults.Record(kind, resourceId, fault);
                }

                if (ledger is not null)
                {
                    await ledger.AppendAsync(patientFaults.Records, cancellationToken);
                }
            }

            IReadOnlyList<PartRecord> parts = await roller.CompleteAsync(cancellationToken);
            await DeleteLeftoverPartsAsync(parts, cancellationToken);
            if (ledger is not null)
            {
                // Before the manifest, so a complete shard's ledger is always present when one was asked for.
                await ledger.CommitAsync(cancellationToken);
            }

            var manifest = new ShardManifest(
                options.ShardIndex,
                options.FirstPatient,
                options.EndPatient,
                roller.KindTotals(),
                parts,
                faults.Counts,
                engine.ModelHash,
                CohortInfo.EngineVersion,
                engine.Options.Seed,
                truncations,
                options.Compress);
            return new GeneratedShard(manifest, ledger?.Lines);
        }
        finally
        {
            await stopWorkers.CancelAsync();

            // A worker's failure completes its channel with that exception, so the committer has already observed
            // every failure that matters; what remains is cancellation by the line above, or a failure the committer
            // never reached because it had stopped for its own reason.
            await Task.WhenAll(workers).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task ProduceAsync(int worker, int workerCount, ChannelWriter<GeneratedPatient> output, CancellationToken cancellationToken)
    {
        Exception? failure = null;
        try
        {
            CohortEngine workerEngine = worker == 0 ? engine : CohortEngine.Create(engine.Overlays, engine.Options);
            for (long i = worker; i < options.Patients; i += workerCount)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long patientIndex = options.FirstPatient + i;
                var patient = new InMemoryResourceWriter();
                var faults = new FaultRecorder();

                // The shard holding a facility's first patient owns the facility: its reference resources travel with
                // that patient, so every facility is emitted exactly once across any split, ahead of its patients.
                long facility = workerEngine.FacilityOf(patientIndex);
                bool ownsFacility = workerEngine.FacilityCount(patientIndex) == facility;
                if (ownsFacility || (options.SelfContained && i == 0))
                {
                    workerEngine.GenerateReference(facility, patient);
                }

                long truncated = workerEngine.GeneratePatient(patientIndex, patient, faults);
                await output.WriteAsync(new GeneratedPatient(patient, truncated, faults), cancellationToken);
            }
        }
        catch (Exception exception)
        {
            failure = exception;
            throw;
        }
        finally
        {
            output.TryComplete(failure);
        }
    }

    /// <summary>Deletes the temp files a killed run of this shard left: those of its parts, ledger and manifest.</summary>
    private async Task DeleteOwnTempFilesAsync(CancellationToken cancellationToken)
    {
        IEnumerable<string> prefixes = ResourceKinds.All.Select(info => RunLayout.PartPrefix(info.Kind, options.ShardIndex))
            .Concat([RunLayout.LedgerPath(options.ShardIndex), RunLayout.ManifestPath(options.ShardIndex)]);
        foreach (string prefix in prefixes)
        {
            await sink.DeleteUncommittedAsync(prefix, cancellationToken);
        }
    }

    /// <summary>
    /// Deletes this shard's parts that an earlier, incomplete run left and this run did not rewrite (higher part
    /// numbers, kinds no longer produced, or the other compression).
    /// </summary>
    private async Task DeleteLeftoverPartsAsync(IReadOnlyList<PartRecord> parts, CancellationToken cancellationToken)
    {
        HashSet<string> written = parts.Select(part => part.Path).ToHashSet(StringComparer.Ordinal);
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            foreach (string path in await sink.ListAsync(RunLayout.PartPrefix(info.Kind, options.ShardIndex), cancellationToken))
            {
                if (!written.Contains(path))
                {
                    await sink.DeleteAsync(path, cancellationToken);
                }
            }
        }
    }

    /// <summary>
    /// One generated patient (with any facility resources it carries), the resources the heavy-tail cap dropped from it,
    /// and the faults injected into the resources it kept, in record order.
    /// </summary>
    private readonly record struct GeneratedPatient(InMemoryResourceWriter Resources, long Truncated, FaultRecorder Faults);

    /// <summary>A generated shard's manifest, and its ledger's line count when a ledger was written.</summary>
    private sealed record GeneratedShard(ShardManifest Manifest, long? LedgerLines);
}
