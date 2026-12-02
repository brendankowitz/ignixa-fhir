// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Operations;

namespace Ignixa.FhirFakes.Cohort.Cli.Running;

/// <summary>
/// Writes one shard's patients, in the order given, into per-kind NDJSON parts (each resource followed by <c>\n</c>).
/// A kind's part opens on its first resource, so no part is ever empty, and rolls (commits, so the kind's next
/// resource opens the next part) only between patients, once it holds at least the part size in uncompressed bytes.
/// Every committed part therefore holds whole patients' resources. Parts still open on dispose are discarded.
/// A failure to discard a part never replaces the failure that made it be discarded: that one propagates, and the discard
/// failure is reported on <paramref name="error"/>. Not thread-safe.
/// </summary>
internal sealed class PartRoller(IRunSink sink, int shardIndex, long partSize, bool compress, TextWriter error) : IAsyncDisposable
{
    private static readonly int KindCount = ResourceKinds.All.Count;

    private readonly OpenPart?[] _open = new OpenPart?[KindCount];
    private readonly int[] _nextPart = new int[KindCount];
    private readonly long[] _resources = new long[KindCount];
    private readonly long[] _bytes = new long[KindCount];
    private readonly List<CommittedPart> _committed = [];
    private readonly ArrayBufferWriter<byte> _batch = new(64 * 1024);

    /// <summary>Uncompressed NDJSON bytes <paramref name="patient"/> would add to a shard.</summary>
    public static long NdjsonLength(InMemoryResourceWriter patient)
    {
        long length = 0;
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            foreach (byte[] resource in patient.Stored(info.Kind))
            {
                length += resource.Length + 1;
            }
        }

        return length;
    }

    /// <summary>
    /// Appends every resource of one patient, kind by kind, then commits each part that has reached the part size.
    /// </summary>
    public async Task AppendPatientAsync(InMemoryResourceWriter patient, CancellationToken cancellationToken)
    {
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            IReadOnlyList<byte[]> resources = patient.Stored(info.Kind);
            if (resources.Count == 0)
            {
                continue;
            }

            _batch.ResetWrittenCount();
            foreach (byte[] resource in resources)
            {
                _batch.Write(resource);
                _batch.Write("\n"u8);
            }

            int kind = (int)info.Kind;
            OpenPart part = _open[kind] ??= await BeginAsync(info, cancellationToken);
            await part.Stream.WriteAsync(_batch.WrittenMemory, cancellationToken);
            part.Resources += resources.Count;
            part.Bytes += _batch.WrittenCount;
            _resources[kind] += resources.Count;
            _bytes[kind] += _batch.WrittenCount;
        }

        // A patient boundary: the only place a part may roll.
        for (int kind = 0; kind < KindCount; kind++)
        {
            if (_open[kind] is { } part && part.Bytes >= partSize)
            {
                await CommitAsync(kind, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Commits every open part and returns all parts this roller committed, in resource kind then part order.
    /// </summary>
    public async Task<IReadOnlyList<PartRecord>> CompleteAsync(CancellationToken cancellationToken)
    {
        for (int kind = 0; kind < KindCount; kind++)
        {
            if (_open[kind] is not null)
            {
                await CommitAsync(kind, cancellationToken);
            }
        }

        return _committed
            .OrderBy(part => part.Kind)
            .ThenBy(part => part.Number)
            .Select(part => part.Record)
            .ToArray();
    }

    /// <summary>Totals for every kind, including kinds with no resources, keyed by kind name in ordinal order.</summary>
    public SortedDictionary<string, KindTotals> KindTotals()
    {
        var totals = new SortedDictionary<string, KindTotals>(StringComparer.Ordinal);
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            totals.Add(info.Name, new KindTotals(_resources[(int)info.Kind], _bytes[(int)info.Kind]));
        }

        return totals;
    }

    /// <summary>
    /// Discards every part not yet committed. Every part is attempted; the first failure propagates and later ones are
    /// reported on standard error.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        ExceptionDispatchInfo? first = null;
        for (int kind = 0; kind < KindCount; kind++)
        {
            if (_open[kind] is not { } part)
            {
                continue;
            }

            _open[kind] = null;
            try
            {
                await DiscardAsync(part);
            }
            catch (Exception exception)
            {
                if (first is null)
                {
                    first = ExceptionDispatchInfo.Capture(exception);
                }
                else
                {
                    await Cleanup.ReportAsync(error, $"Discarding the unfinished part {part.Path}", exception);
                }
            }
        }

        first?.Throw();
    }

    private async Task DiscardAsync(OpenPart part)
    {
        try
        {
            // Closing a gzip stream flushes its trailer into the temp file, which disposing the writer then deletes.
            if (compress)
            {
                await part.Stream.DisposeAsync();
            }
        }
        catch (Exception)
        {
            await Cleanup.DisposeAfterFailureAsync(error, $"Deleting the unfinished part {part.Path}", part.Writer);
            throw;
        }

        await part.Writer.DisposeAsync();
    }

    private async Task<OpenPart> BeginAsync(ResourceKindInfo info, CancellationToken cancellationToken)
    {
        int number = _nextPart[(int)info.Kind]++;
        string path = RunLayout.PartPath(info.Kind, shardIndex, number, compress);
        IPartWriter writer = await sink.BeginPartAsync(path, cancellationToken);
        Stream stream = compress ? new GZipStream(writer.Stream, CompressionLevel.Optimal, leaveOpen: false) : writer.Stream;
        return new OpenPart(info, number, path, writer, stream);
    }

    private async Task CommitAsync(int kind, CancellationToken cancellationToken)
    {
        OpenPart part = _open[kind]!;
        _open[kind] = null;
        PartCommit commit;
        try
        {
            if (compress)
            {
                // The gzip trailer must reach the part before it is hashed and published.
                await part.Stream.DisposeAsync();
            }

            commit = await part.Writer.CommitAsync(cancellationToken);
        }
        catch (Exception)
        {
            await Cleanup.DisposeAfterFailureAsync(error, $"Deleting the uncommitted part {part.Path}", part.Writer);
            throw;
        }

        await part.Writer.DisposeAsync();
        _committed.Add(new CommittedPart(
            part.Info.Kind,
            part.Number,
            new PartRecord(part.Info.Name, part.Path, part.Bytes, part.Resources, commit.Sha256)));
    }

    private sealed class OpenPart(ResourceKindInfo info, int number, string path, IPartWriter writer, Stream stream)
    {
        public ResourceKindInfo Info { get; } = info;

        public int Number { get; } = number;

        public string Path { get; } = path;

        public IPartWriter Writer { get; } = writer;

        /// <summary>Where resources are written: <see cref="Writer"/>'s stream, or a gzip stream over it.</summary>
        public Stream Stream { get; } = stream;

        public long Resources { get; set; }

        public long Bytes { get; set; }
    }

    private sealed record CommittedPart(ResourceKind Kind, int Number, PartRecord Record);
}
