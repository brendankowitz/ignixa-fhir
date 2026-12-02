// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Cli.Running;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Running;

/// <summary>
/// Runs shards of <see cref="RunModel"/> (the shipped default model at CI-scale chart density) into temporary directories and
/// reads the results back.
/// </summary>
internal static class RunHarness
{
    public const ulong Seed = 42;

    private static readonly Lazy<EffectiveModel> Model = new(ModelLoader.LoadDefault);

    // CI scale: chart density 0.1, so run tests stay small and do not scale with the default model's calibration.
    private static readonly Lazy<EffectiveModel> LazyRunModel = new(() => Patched("""{"volumes":{"chart":{"density":0.1}}}"""));

    /// <summary>The shipped default model: what the CLI loads without layers.</summary>
    public static EffectiveModel DefaultModel => Model.Value;

    /// <summary>The model every harness run and <see cref="PerPatientNdjson"/> use: the shipped default at chart density 0.1.</summary>
    public static EffectiveModel RunModel => LazyRunModel.Value;

    /// <summary>Loads the shipped default model with <paramref name="patchJson"/> merged over it.</summary>
    public static EffectiveModel Patched(string patchJson) =>
        ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("patch", (JsonObject)JsonNode.Parse(patchJson)!)]);

    public static RunOptions Options(
        long first,
        long end,
        int shard = 0,
        int parallelism = 4,
        long partSize = 256_000_000,
        long maxPatients = 10_000,
        long maxBytes = 10_000_000_000,
        bool compress = false,
        bool force = false,
        long? ledgerCap = null) =>
        new(shard, first, end, parallelism, partSize, maxPatients, maxBytes, compress, force, ledgerCap);

    public static Task<int> RunAsync(string root, RunOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(new LocalFileSink(root), options, cancellationToken);

    public static Task<int> RunAsync(IRunSink sink, RunOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(sink, options, RunModel, cancellationToken);

    public static Task<int> RunAsync(IRunSink sink, RunOptions options, EffectiveModel model, CancellationToken cancellationToken = default) =>
        new ShardRunner(sink, CohortEngine.Create(model, new EngineOptions(Seed)), options, TextWriter.Null, TextWriter.Null).RunAsync(cancellationToken);

    /// <summary>Runs every shard of a <paramref name="patients"/>-patient run split <paramref name="shards"/> ways into <paramref name="root"/>.</summary>
    public static async Task RunShardsAsync(string root, long patients, int shards, long partSize = 256_000_000, EffectiveModel? model = null)
    {
        for (int i = 0; i < shards; i++)
        {
            (long first, long end) = ShardMath.Range(patients, shards, i);
            int exit = await RunAsync(new LocalFileSink(root), Options(first, end, shard: i, partSize: partSize), model ?? RunModel);
            if (exit != ExitCodes.Ok)
            {
                throw new InvalidOperationException($"Shard {i} exited {exit}.");
            }
        }
    }

    /// <summary>Every file under <paramref name="root"/> (temp files included), as sorted run-relative paths.</summary>
    public static string[] Files(string root) =>
        Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'))
                .Order(StringComparer.Ordinal)
                .ToArray()
            : [];

    /// <summary>
    /// Part files only (everything under a kind directory, so not <c>_manifests/</c>, <c>_ledger/</c> or run-root files), as
    /// sorted run-relative paths.
    /// </summary>
    public static string[] PartFiles(string root) =>
        Files(root).Where(path => path.Contains('/', StringComparison.Ordinal) && !path.StartsWith('_')).ToArray();

    /// <summary>The lines of shard <paramref name="shard"/>'s fault ledger, as (kind name, resource id, fault name).</summary>
    public static (string Kind, string Id, string Fault)[] ReadLedger(string root, int shard) =>
        File.ReadAllLines(FullPath(root, RunLayout.LedgerPath(shard)))
            .Select(line => JsonNode.Parse(line)!.AsObject())
            .Select(line => ((string)line["kind"]!, (string)line["id"]!, (string)line["fault"]!))
            .ToArray();

    /// <summary>Lower-case hex SHA-256 of every file, keyed by run-relative path.</summary>
    public static SortedDictionary<string, string> Checksums(string root)
    {
        var checksums = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in Files(root))
        {
            checksums.Add(path, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(FullPath(root, path)))));
        }

        return checksums;
    }

    public static bool ManifestExists(string root, int shard) => File.Exists(FullPath(root, RunLayout.ManifestPath(shard)));

    public static ShardManifest ReadManifest(string root, int shard) => ShardManifestJson.Parse(File.ReadAllBytes(FullPath(root, RunLayout.ManifestPath(shard))));

    /// <summary>Reads a part, decompressing <c>.gz</c> parts.</summary>
    public static byte[] ReadPart(string root, string path)
    {
        byte[] stored = File.ReadAllBytes(FullPath(root, path));
        if (!path.EndsWith(".gz", StringComparison.Ordinal))
        {
            return stored;
        }

        using var gzip = new GZipStream(new MemoryStream(stored), CompressionMode.Decompress);
        using var plain = new MemoryStream();
        gzip.CopyTo(plain);
        return plain.ToArray();
    }

    /// <summary>
    /// For each kind with parts, the SHA-256 and length of its (decompressed) parts concatenated in shard then part
    /// order. Digests rather than bytes, because dictionary entries compare by value only for value-like types.
    /// </summary>
    public static SortedDictionary<string, string> ConcatenatedByKind(string root)
    {
        var byKind = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (IGrouping<string, string> kind in PartFiles(root).GroupBy(path => path[..path.LastIndexOf('/')]))
        {
            byte[] concatenated = kind.Order(StringComparer.Ordinal).SelectMany(path => ReadPart(root, path)).ToArray();
            byKind.Add(kind.Key, $"{Convert.ToHexStringLower(SHA256.HashData(concatenated))} ({concatenated.Length} bytes)");
        }

        return byKind;
    }

    /// <summary>The kind whose parts live at <paramref name="path"/>.</summary>
    public static ResourceKind KindOf(string path)
    {
        string[] segments = path.Split('/');
        return ResourceKinds.All.Single(info => info.ResourceType == segments[0] && info.PathSegment == segments[1]).Kind;
    }

    /// <summary>
    /// Each patient's NDJSON per kind, generated directly by the engine; a facility's first patient carries the
    /// facility's reference resources, as in a run.
    /// </summary>
    public static byte[][][] PerPatientNdjson(long first, long end)
    {
        CohortEngine engine = CohortEngine.Create(RunModel, new EngineOptions(Seed));
        int patientsPerFacility = RunModel.Model.Topology.PatientsPerFacility;
        var patients = new byte[end - first][][];
        for (long p = first; p < end; p++)
        {
            var writer = new InMemoryResourceWriter();
            if (p % patientsPerFacility == 0)
            {
                engine.GenerateReference(p / patientsPerFacility, writer);
            }

            engine.GeneratePatient(p, writer);
            patients[p - first] = ResourceKinds.All
                .Select(info => writer.Get(info.Kind).SelectMany(resource => resource.Append((byte)'\n')).ToArray())
                .ToArray();
        }

        return patients;
    }

    public static string FullPath(string root, string path) => Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
}
