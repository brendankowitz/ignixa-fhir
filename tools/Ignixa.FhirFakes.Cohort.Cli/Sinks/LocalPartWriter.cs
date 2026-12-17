// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Runtime.ExceptionServices;
using System.Security.Cryptography;

namespace Ignixa.FhirFakes.Cohort.Cli.Sinks;

/// <summary>
/// Writes a part to <c>&lt;target&gt;.&lt;random&gt;.tmp</c> beside the target and publishes it with a
/// rename, so the target path only ever holds a complete file. The random suffix only keeps concurrent
/// writers of the same target apart; it never affects the bytes written.
/// </summary>
internal sealed class LocalPartWriter : IPartWriter
{
    private const int MaxMoveRetries = 5;

    private readonly string _targetPath;
    private readonly string _tempPath;
    private readonly FileStream _file;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly HashingWriteStream _stream;
    private bool _committed;
    private bool _disposed;

    private LocalPartWriter(string targetPath, string tempPath, FileStream file)
    {
        _targetPath = targetPath;
        _tempPath = tempPath;
        _file = file;
        _stream = new HashingWriteStream(file, _hash);
    }

    public Stream Stream => _stream;

    /// <summary>Creates the temp file for <paramref name="targetPath"/>, whose directory must exist.</summary>
    public static LocalPartWriter Create(string targetPath)
    {
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}{LocalFileSink.TempSuffix}";
        var file = new FileStream(
            tempPath,
            new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous,
            });
        return new LocalPartWriter(targetPath, tempPath, file);
    }

    public async Task<PartCommit> CommitAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_committed)
        {
            throw new InvalidOperationException("The part has already been committed.");
        }

        if (_stream.Faulted)
        {
            throw new InvalidOperationException("A write to the part failed, so it cannot be committed.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        await _file.FlushAsync(cancellationToken);

        // Flushed to disk before the rename publishes it, so a crash never leaves an empty or torn file at the
        // target. The rename itself is not made durable (that needs a directory fsync on Linux).
#pragma warning disable CA1849 // FlushAsync has no flush-to-disk overload; the synchronous call is the durability barrier.
        _file.Flush(flushToDisk: true);
#pragma warning restore CA1849
        var length = _file.Length;
        await _file.DisposeAsync();
        var sha256 = Convert.ToHexStringLower(_hash.GetHashAndReset());

        await MoveWithRetryAsync(cancellationToken);
        _committed = true;
        return new PartCommit(sha256, length);
    }

    /// <summary>
    /// Closes the part and, unless it was committed, deletes its temp file. A failure closing the file (flushing buffered
    /// bytes, for example on a full disk) propagates; the delete is attempted regardless, as the file closes either way, and
    /// if it fails as well both failures are thrown together, the close failure first, so neither hides the other.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ExceptionDispatchInfo? closeFailure = null;
        try
        {
            await _stream.DisposeAsync();
            await _file.DisposeAsync();
        }
        catch (Exception exception)
        {
            closeFailure = ExceptionDispatchInfo.Capture(exception);
        }
        finally
        {
            _hash.Dispose();
        }

        if (!_committed)
        {
            try
            {
                File.Delete(_tempPath);
            }
            catch (Exception deleteFailure) when (closeFailure is not null)
            {
                throw new AggregateException(
                    $"Closing the temp file of {Path.GetFileName(_targetPath)} failed, and so did deleting it.", closeFailure.SourceException, deleteFailure);
            }
        }

        closeFailure?.Throw();
    }

    // Windows can refuse a replacing rename transiently (sharing violation, or access denied while another
    // writer is replacing the same target); POSIX rename is atomic and does not hit this path.
    private async Task MoveWithRetryAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(_tempPath, _targetPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < MaxMoveRetries)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10 << attempt), cancellationToken);
            }
        }
    }
}
