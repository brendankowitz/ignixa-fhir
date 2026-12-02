// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Cli.Corpus;

/// <summary>
/// Reads a zip entry's data and, at its end, checks its CRC-32 and length against the values the archive records for the
/// entry. The platform's entry streams do not do this on every runtime the CLI supports, so a corrupt entry could
/// otherwise decompress, or copy out of a stored entry, as altered data. Read-only and forward-only; disposes the entry
/// stream.
/// </summary>
internal sealed class CheckedZipEntryStream(Stream entry, uint expectedCrc, long expectedLength) : Stream
{
    private readonly Crc32 _crc = new();
    private long _length;
    private bool _checked;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    /// <exception cref="InvalidDataException">The entry's data does not match its recorded CRC-32 or length.</exception>
    public override int Read(Span<byte> buffer) => Counted(entry.Read(buffer), buffer);

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <exception cref="InvalidDataException">The entry's data does not match its recorded CRC-32 or length.</exception>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Counted(await entry.ReadAsync(buffer, cancellationToken), buffer.Span);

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
            entry.Dispose();
        }

        base.Dispose(disposing);
    }

    private int Counted(int read, ReadOnlySpan<byte> buffer)
    {
        if (read > 0)
        {
            _crc.Append(buffer[..read]);
            _length += read;
            if (_length > expectedLength)
            {
                throw Corrupt();
            }
        }
        else if (!_checked && buffer.Length > 0)
        {
            _checked = true;
            if (_length != expectedLength || _crc.Value != expectedCrc)
            {
                throw Corrupt();
            }
        }

        return read;
    }

    private static InvalidDataException Corrupt() =>
        new("the archive entry is corrupt: its data does not match the CRC-32 and length the archive records for it.");
}
