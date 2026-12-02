// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers.Binary;
using System.IO.Compression;

namespace Ignixa.FhirFakes.Cohort.Cli.Corpus;

/// <summary>
/// Decompresses one gzip member and, at its end, checks the member's trailer (CRC-32 and length of the data) against what
/// was decompressed. <see cref="GZipStream"/> alone returns a truncated stream's prefix as if it were whole; this throws
/// instead. Read-only and forward-only; disposes the compressed stream.
/// </summary>
/// <remarks>
/// The trailer read is the compressed stream's last eight bytes, so concatenated gzip members (which
/// <see cref="GZipStream"/> decompresses as one) fail the check too, as do bytes after the member.
/// </remarks>
internal sealed class CheckedGzipStream : Stream
{
    private const int TrailerLength = 8;

    private readonly TailStream _compressed;
    private readonly GZipStream _gzip;
    private readonly Crc32 _crc = new();
    private long _length;
    private bool _checked;

    public CheckedGzipStream(Stream compressed)
    {
        ArgumentNullException.ThrowIfNull(compressed);
        _compressed = new TailStream(compressed);
        _gzip = new GZipStream(_compressed, CompressionMode.Decompress);
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    /// <exception cref="InvalidDataException">The data is not gzip, or is truncated or corrupt.</exception>
    public override int Read(Span<byte> buffer)
    {
        int read = _gzip.Read(buffer);
        if (read > 0)
        {
            Count(buffer[..read]);
        }
        else if (!_checked && buffer.Length > 0)
        {
            _compressed.CopyTo(Stream.Null);
            Check();
        }

        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <exception cref="InvalidDataException">The data is not gzip, or is truncated or corrupt.</exception>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int read = await _gzip.ReadAsync(buffer, cancellationToken);
        if (read > 0)
        {
            Count(buffer.Span[..read]);
        }
        else if (!_checked && buffer.Length > 0)
        {
            await _compressed.CopyToAsync(Stream.Null, cancellationToken);
            Check();
        }

        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _gzip.Dispose();
            _compressed.Dispose();
        }

        base.Dispose(disposing);
    }

    private void Count(ReadOnlySpan<byte> data)
    {
        _crc.Append(data);
        _length += data.Length;
    }

    private void Check()
    {
        _checked = true;
        ReadOnlySpan<byte> trailer = _compressed.Tail;
        bool whole = trailer.Length == TrailerLength
            && BinaryPrimitives.ReadUInt32LittleEndian(trailer) == _crc.Value
            && BinaryPrimitives.ReadUInt32LittleEndian(trailer[4..]) == (uint)_length;
        if (!whole)
        {
            throw new InvalidDataException(
                "the gzip data is truncated or corrupt: its trailer does not match the decompressed data (concatenated gzip members are not supported).");
        }
    }

    // Passes reads through, keeping the last TrailerLength bytes read.
    private sealed class TailStream(Stream inner) : Stream
    {
        private readonly byte[] _tail = new byte[TrailerLength];
        private int _tailLength;

        public ReadOnlySpan<byte> Tail => _tail.AsSpan(0, _tailLength);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(Span<byte> buffer)
        {
            int read = inner.Read(buffer);
            Keep(buffer[..read]);
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await inner.ReadAsync(buffer, cancellationToken);
            Keep(buffer.Span[..read]);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }

        private void Keep(ReadOnlySpan<byte> read)
        {
            if (read.Length >= TrailerLength)
            {
                read[^TrailerLength..].CopyTo(_tail);
                _tailLength = TrailerLength;
                return;
            }

            int kept = Math.Min(_tailLength, TrailerLength - read.Length);
            _tail.AsSpan(_tailLength - kept, kept).CopyTo(_tail);
            read.CopyTo(_tail.AsSpan(kept));
            _tailLength = kept + read.Length;
        }
    }
}
