// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Operations;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Cli.Running;

/// <summary>
/// Writes one shard's fault ledger (<see cref="RunLayout.LedgerPath"/>) through the sink, one compact line
/// <c>{"kind":"&lt;kind name&gt;","id":"&lt;resource id&gt;","fault":"&lt;fault name&gt;"}</c> per fault in the order
/// appended, up to a line cap: faults past the cap are not written (the shard manifest still counts them). Like a part, the
/// ledger becomes visible only on <see cref="CommitAsync"/>; disposing it uncommitted discards it. Not thread-safe.
/// </summary>
internal sealed class LedgerWriter : IAsyncDisposable
{
    private static readonly JsonEncodedText KindProperty = JsonEncodedText.Encode("kind");
    private static readonly JsonEncodedText IdProperty = JsonEncodedText.Encode("id");
    private static readonly JsonEncodedText FaultProperty = JsonEncodedText.Encode("fault");
    private static readonly JsonEncodedText[] KindNames = [.. ResourceKinds.All.Select(info => JsonEncodedText.Encode(info.Name))];
    private static readonly JsonEncodedText[] FaultNames = [.. FaultCatalogue.All.Select(entry => JsonEncodedText.Encode(entry.Name))];

    private readonly IPartWriter _part;
    private readonly long _cap;
    private readonly ArrayBufferWriter<byte> _batch = new(16 * 1024);
    private readonly Utf8JsonWriter _json;

    private LedgerWriter(IPartWriter part, long cap)
    {
        _part = part;
        _cap = cap;
        _json = new Utf8JsonWriter(_batch);
    }

    /// <summary>Lines written so far; at most the cap.</summary>
    public long Lines { get; private set; }

    /// <summary>Starts shard <paramref name="shard"/>'s ledger, to hold at most <paramref name="cap"/> lines.</summary>
    public static async Task<LedgerWriter> BeginAsync(IRunSink sink, int shard, long cap, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cap);
        return new LedgerWriter(await sink.BeginPartAsync(RunLayout.LedgerPath(shard), cancellationToken), cap);
    }

    /// <summary>Appends one line per fault in <paramref name="faults"/>, in order, while under the cap.</summary>
    public async Task AppendAsync(IReadOnlyList<(ResourceKind Kind, string ResourceId, FaultKind Fault)> faults, CancellationToken cancellationToken)
    {
        if (Lines == _cap)
        {
            return;
        }

        _batch.ResetWrittenCount();
        foreach ((ResourceKind kind, string resourceId, FaultKind fault) in faults)
        {
            if (Lines == _cap)
            {
                break;
            }

            _json.Reset(_batch);
            _json.WriteStartObject();
            _json.WriteString(KindProperty, KindNames[(int)kind]);
            _json.WriteString(IdProperty, resourceId);
            _json.WriteString(FaultProperty, FaultNames[(int)fault]);
            _json.WriteEndObject();
            await _json.FlushAsync(cancellationToken);
            _batch.Write("\n"u8);
            Lines++;
        }

        if (_batch.WrittenCount > 0)
        {
            await _part.Stream.WriteAsync(_batch.WrittenMemory, cancellationToken);
        }
    }

    /// <summary>Publishes the ledger; callable once.</summary>
    public Task CommitAsync(CancellationToken cancellationToken) => _part.CommitAsync(cancellationToken);

    /// <summary>Discards the ledger unless it was committed.</summary>
    public async ValueTask DisposeAsync()
    {
        await _json.DisposeAsync();
        await _part.DisposeAsync();
    }
}
