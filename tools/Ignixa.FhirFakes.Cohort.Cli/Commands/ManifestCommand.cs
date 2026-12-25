// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Globalization;
using System.Text;
using Ignixa.FhirFakes.Cohort.Cli.Running;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Operations;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// The <c>manifest</c> verb. <c>merge</c> turns the shard manifests of a run made shard by shard (<c>run --shard</c> or
/// <c>--plan</c>, which write no import manifest) into the run's <see cref="RunLayout.ImportManifestFile"/>, the one a whole run
/// of the same parts writes, and prints the run's totals.
/// </summary>
/// <remarks>
/// <para>Every check happens before anything is written. Refused with <see cref="ExitCodes.Mismatch"/> when the shards are not
/// one run's (they differ in seed, model hash or engine version, a manifest is filed under another shard's name, or their
/// patient ranges do not follow on), or disagree with the run's <c>plan.json</c> (seed, model hash, engine version, shard
/// ranges), or an uncompressed part is not of the length its manifest records; refused with <see cref="ExitCodes.Refused"/>
/// when the run is incomplete: a shard below the highest one has no manifest, or, with a <c>plan.json</c>, any of the plan's
/// shards has none, or a part a manifest lists is missing. Part contents are not hashed. Without a plan, missing shards above the highest
/// complete one cannot be seen, so standard error says so and names the patients covered.</para>
/// <para>As with <c>run</c>, a run with compressed parts, or without parts, gets no import manifest (and loses any earlier
/// one), since <c>$import</c> takes neither; its totals are still printed and the exit is <see cref="ExitCodes.Ok"/>. A run
/// with too many parts for one request gets a numbered set (<see cref="ImportManifestFile"/>).</para>
/// <para>Merge requires a quiescent run: no shard may be generating while it runs. A shard that starts generating removes
/// the import manifest first, but one regenerated while the merge reads the manifests can leave an import manifest that
/// lists parts the shard has since replaced; merge again once every shard has finished.</para>
/// </remarks>
internal static class ManifestCommand
{
    public static Command Create()
    {
        var command = new Command("manifest", "Work with a run's shard manifests");
        command.Subcommands.Add(CreateMerge());
        return command;
    }

    private static Command CreateMerge()
    {
        var runOption = new Option<string>("--run") { Description = "The run directory (holding _manifests/), or a sink URI", Required = true };
        var urlPrefixOption = new Option<string?>("--url-prefix")
        {
            Description = ImportManifestFile.UrlPrefixDescription,
        };
        var command = new Command(
            "merge",
            $"Write a sharded run's {RunLayout.ImportManifestFile} from its shard manifests and print the run's totals; refused when the shards are not one run's " +
            "or a part's length is not the one recorded (exit 3), or the run is incomplete or a part is missing (exit 2)");
        command.Options.Add(runOption);
        command.Options.Add(urlPrefixOption);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            TextWriter error = parseResult.InvocationConfiguration.Error;
            try
            {
                return await MergeAsync(
                    parseResult.GetValue(runOption)!,
                    parseResult.GetValue(urlPrefixOption),
                    parseResult.InvocationConfiguration.Output,
                    error,
                    cancellationToken);
            }
            catch (CommandFailedException failure)
            {
                await error.WriteLineAsync(failure.Message);
                return failure.ExitCode;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await error.WriteLineAsync("manifest merge was cancelled.");
                return ExitCodes.Error;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                await error.WriteLineAsync($"Could not merge the run's manifests: {exception.Message}");
                return ExitCodes.Error;
            }
        });

        return command;
    }

    private static async Task<int> MergeAsync(string run, string? urlPrefix, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (urlPrefix is not null)
        {
            ImportManifestFile.RequireUrlPrefix(urlPrefix);
        }

        RunLocation location;
        IRunSink sink;
        try
        {
            location = RunLocation.Parse(run, Environment.CurrentDirectory);
            sink = RunSinkFactory.Create(location);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            throw Failed($"Invalid --run: {exception.Message}");
        }

        ShardManifest[] manifests = await ReadManifestsAsync(sink, cancellationToken);
        CheckOneRun(manifests);
        bool planned = await CheckPlanAsync(sink, manifests, cancellationToken);
        await CheckPartsAsync(sink, manifests, cancellationToken);
        if (!planned)
        {
            await error.WriteLineAsync(
                $"Note: the run has no {RunLayout.PlanFile}, so shards after shard {manifests[^1].ShardIndex} cannot be checked; " +
                $"the merged shards cover patients [{manifests[0].FirstPatient}, {manifests[^1].EndPatient}).");
        }

        await output.WriteAsync(Totals(manifests));
        await ImportManifestFile.WriteAsync(
            sink, manifests, urlPrefix ?? ImportManifestFile.DefaultUrlPrefix(location), output, error, ImportManifestFile.MaxInputsPerFile, cancellationToken);
        return ExitCodes.Ok;
    }

    /// <summary>Reads every shard manifest of the run, in shard order, each checked to be filed under its own shard.</summary>
    private static async Task<ShardManifest[]> ReadManifestsAsync(IRunSink sink, CancellationToken cancellationToken)
    {
        string[] paths = [.. (await sink.ListAsync(RunLayout.ManifestPrefix, cancellationToken)).Where(path => path.EndsWith(".json", StringComparison.Ordinal))];
        if (paths.Length == 0)
        {
            throw Failed($"--run holds no shard manifest ({RunLayout.ManifestPrefix}shard-*.json): it is not a run directory, or no shard of it is complete.");
        }

        var manifests = new ShardManifest[paths.Length];
        for (int i = 0; i < paths.Length; i++)
        {
            ShardManifest manifest;
            try
            {
                manifest = ShardManifestJson.Parse(await sink.ReadSmallFileAsync(paths[i], cancellationToken));
            }
            catch (FormatException exception)
            {
                throw Failed($"The shard manifest {paths[i]} is unreadable: {exception.Message}");
            }

            if (!string.Equals(RunLayout.ManifestPath(manifest.ShardIndex), paths[i], StringComparison.Ordinal))
            {
                throw Mismatch($"{paths[i]} holds shard {manifest.ShardIndex}'s manifest, which belongs at {RunLayout.ManifestPath(manifest.ShardIndex)}.");
            }

            manifests[i] = manifest;
        }

        return [.. manifests.OrderBy(manifest => manifest.ShardIndex)];
    }

    /// <summary>Checks the shards share one seed, model and engine, and follow on from shard 0 with no gap.</summary>
    private static void CheckOneRun(ShardManifest[] manifests)
    {
        ShardManifest first = manifests[0];
        foreach (ShardManifest other in manifests)
        {
            if ((other.Seed, other.ModelHash, other.EngineVersion) != (first.Seed, first.ModelHash, first.EngineVersion))
            {
                throw Mismatch(
                    $"the shards are not one run's: shard {first.ShardIndex} has seed {first.Seed}, model hash {first.ModelHash} and engine version {first.EngineVersion}, " +
                    $"but shard {other.ShardIndex} has seed {other.Seed}, model hash {other.ModelHash} and engine version {other.EngineVersion}.");
            }
        }

        for (int i = 0; i < manifests.Length; i++)
        {
            if (manifests[i].ShardIndex != i)
            {
                throw Incomplete(i, $"shard {manifests[i].ShardIndex} is");
            }

            if (i > 0 && manifests[i].FirstPatient != manifests[i - 1].EndPatient)
            {
                throw Mismatch(
                    $"shard {i} covers patients [{manifests[i].FirstPatient}, {manifests[i].EndPatient}), but shard {i - 1} ends at patient {manifests[i - 1].EndPatient}; " +
                    "the shards are not one split of one run.");
            }
        }
    }

    /// <summary>
    /// When the run has a <c>plan.json</c>, checks the shards are exactly the plan's: its seed, model, engine version and every
    /// one of its shards. Returns false when there is no plan to check against.
    /// </summary>
    private static async Task<bool> CheckPlanAsync(IRunSink sink, ShardManifest[] manifests, CancellationToken cancellationToken)
    {
        if (!await sink.ExistsAsync(RunLayout.PlanFile, cancellationToken))
        {
            return false;
        }

        RunPlan plan;
        try
        {
            plan = RunPlanJson.Parse(await sink.ReadSmallFileAsync(RunLayout.PlanFile, cancellationToken));
        }
        catch (FormatException exception)
        {
            throw Failed($"The run's {RunLayout.PlanFile} is unreadable: {exception.Message}");
        }

        ShardManifest first = manifests[0];
        if ((plan.Seed, plan.ModelHash, plan.EngineVersion) != (first.Seed, first.ModelHash, first.EngineVersion) || manifests.Length > plan.Shards)
        {
            throw Mismatch(
                $"the run's {RunLayout.PlanFile} has seed {plan.Seed}, model hash {plan.ModelHash}, engine version {plan.EngineVersion} and {plan.Shards} shards, " +
                $"but the run holds {manifests.Length} shards with seed {first.Seed}, model hash {first.ModelHash} and engine version {first.EngineVersion}.");
        }

        foreach (ShardManifest manifest in manifests)
        {
            (long planFirst, long planEnd) = ShardMath.Range(plan.Patients, plan.Shards, manifest.ShardIndex);
            if ((manifest.FirstPatient, manifest.EndPatient) != (planFirst, planEnd))
            {
                throw Mismatch(
                    $"shard {manifest.ShardIndex} covers patients [{manifest.FirstPatient}, {manifest.EndPatient}), but the run's {RunLayout.PlanFile} gives it [{planFirst}, {planEnd}).");
            }
        }

        if (manifests.Length < plan.Shards)
        {
            throw Incomplete(manifests.Length, $"the run's {RunLayout.PlanFile} has {plan.Shards} shards, of which {manifests.Length} are");
        }

        return true;
    }

    /// <summary>
    /// Checks every part the manifests list is there with its recorded length (<see cref="DamagedPart"/>), several shards at a
    /// time since a large run has millions of parts, and refuses naming the first damaged one in shard order.
    /// </summary>
    private static async Task CheckPartsAsync(IRunSink sink, ShardManifest[] manifests, CancellationToken cancellationToken)
    {
        var damaged = new DamagedPart?[manifests.Length];
        await Parallel.ForAsync(
            0, manifests.Length, cancellationToken, async (shard, token) => damaged[shard] = await DamagedPart.FindAsync(sink, manifests[shard], token));
        for (int shard = 0; shard < damaged.Length; shard++)
        {
            if (damaged[shard] is { } part)
            {
                throw new CommandFailedException(
                    part.IsMissing ? ExitCodes.Refused : ExitCodes.Mismatch,
                    $"Refusing to merge: shard {shard}'s manifest lists {part.Describe()}. Regenerate the shard with run --force, then merge again. Nothing was written.");
            }
        }
    }

    /// <summary>The run's totals, summed over its shards, with kinds in dependency order.</summary>
    private static string Totals(ShardManifest[] manifests)
    {
        ShardManifest first = manifests[0];
        long resources = manifests.Sum(manifest => manifest.Kinds.Values.Sum(kind => kind.Resources));
        long bytes = manifests.Sum(manifest => manifest.Kinds.Values.Sum(kind => kind.Bytes));
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Run: {manifests.Length} {(manifests.Length == 1 ? "shard" : "shards")}, patients [{first.FirstPatient}, {manifests[^1].EndPatient}), ")
            .Append(CultureInfo.InvariantCulture, $"seed {first.Seed}, model hash {first.ModelHash}, engine version {first.EngineVersion}\n")
            .Append(CultureInfo.InvariantCulture, $"Totals: {resources} resources, {bytes} bytes (uncompressed) in {manifests.Sum(manifest => manifest.Parts.Count)} parts; ")
            .Append(CultureInfo.InvariantCulture, $"{manifests.Sum(manifest => manifest.FaultCounts.Values.Sum())} faults; ")
            .Append(CultureInfo.InvariantCulture, $"{manifests.Sum(manifest => manifest.Truncations)} resources dropped by the heavy-tail cap\n");
        foreach (ResourceKindInfo kind in ResourceKinds.All)
        {
            KindTotals[] totals = [.. manifests.Select(manifest => manifest.Kinds.GetValueOrDefault(kind.Name)).OfType<KindTotals>()];
            if (totals.Length > 0)
            {
                text.Append(CultureInfo.InvariantCulture, $"  {kind.Name}: {totals.Sum(t => t.Resources)} resources, {totals.Sum(t => t.Bytes)} bytes\n");
            }
        }

        return text.ToString();
    }

    private static CommandFailedException Incomplete(int shard, string context) => new(
        ExitCodes.Refused,
        $"Refusing to merge: shard {shard} has no manifest ({context} complete); it is missing or incomplete. Run it, then merge again. Nothing was written.");

    private static CommandFailedException Failed(string message) => new(ExitCodes.Error, message);

    private static CommandFailedException Mismatch(string reason) => new(ExitCodes.Mismatch, $"Refusing to merge: {reason} Nothing was written.");
}
