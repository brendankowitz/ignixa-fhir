// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Cli.Sinks;

/// <summary>
/// Destination for one run's output. Paths are run-relative, use forward slashes, and must not be
/// rooted or contain empty, <c>.</c> or <c>..</c> segments, backslashes or colons; invalid paths throw
/// <see cref="ArgumentException"/>. Files become visible only when complete: a reader never observes a
/// partially written file.
/// </summary>
internal interface IRunSink
{
    /// <summary>Starts writing a file that becomes visible at <paramref name="relativePath"/> only on commit.</summary>
    Task<IPartWriter> BeginPartAsync(string relativePath, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(string relativePath, CancellationToken cancellationToken);

    /// <summary>Returns the stored length in bytes of a committed file, or null when none exists.</summary>
    Task<long?> GetLengthAsync(string relativePath, CancellationToken cancellationToken);

    /// <summary>
    /// Lists committed files whose run-relative path starts with <paramref name="relativePrefix"/>
    /// (string prefix, as in blob listings: <c>"a/"</c> is a directory, <c>"a/1"</c> also matches <c>a/10</c>;
    /// empty lists the whole run), sorted ordinally.
    /// </summary>
    Task<IReadOnlyList<string>> ListAsync(string relativePrefix, CancellationToken cancellationToken);

    /// <summary>Deletes a committed file; deleting a missing file is not an error.</summary>
    Task DeleteAsync(string relativePath, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the uncommitted remains, left by a killed process, of every file whose run-relative path starts with
    /// <paramref name="relativePrefix"/> (as for <see cref="ListAsync"/>). No other writer of those files may be running.
    /// </summary>
    Task DeleteUncommittedAsync(string relativePrefix, CancellationToken cancellationToken);

    /// <summary>Writes and commits a whole file with the same atomicity as <see cref="BeginPartAsync"/>.</summary>
    Task WriteSmallFileAsync(string relativePath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken);

    /// <summary>
    /// Writes and commits a whole file, as <see cref="WriteSmallFileAsync"/>, only when no file exists at
    /// <paramref name="relativePath"/>: create-if-absent in one atomic step, so of concurrent creators exactly one succeeds.
    /// That holds on NTFS and on POSIX file systems with hard links; on a file system without either, a race between
    /// creators is last-writer-wins.
    /// </summary>
    /// <returns>True when this call created the file; false, having written nothing, when a file was already there.</returns>
    Task<bool> TryCreateSmallFileAsync(string relativePath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken);

    /// <summary>Reads a whole committed file, such as a shard manifest.</summary>
    /// <exception cref="FileNotFoundException">No committed file exists at <paramref name="relativePath"/>.</exception>
    Task<byte[]> ReadSmallFileAsync(string relativePath, CancellationToken cancellationToken);

    /// <summary>Opens a committed file of any size for reading; the caller disposes the stream.</summary>
    /// <exception cref="FileNotFoundException">No committed file exists at <paramref name="relativePath"/>.</exception>
    Task<Stream> OpenReadAsync(string relativePath, CancellationToken cancellationToken);
}
