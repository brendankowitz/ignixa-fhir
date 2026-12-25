// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.RegularExpressions;

namespace Ignixa.FhirFakes.Cohort.Cli.Sinks;

/// <summary>
/// Run sink over a local directory (created on first write). Parts are written beside their target as
/// <c>*.tmp</c> files and renamed on commit; <c>*.tmp</c> files are never listed and cannot be targets.
/// </summary>
internal sealed partial class LocalFileSink : IRunSink
{
    internal const string TempSuffix = ".tmp";

    private readonly string _root;

    public LocalFileSink(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        _root = Path.GetFullPath(rootDirectory);
    }

    public Task<IPartWriter> BeginPartAsync(string relativePath, CancellationToken cancellationToken)
    {
        var target = ToFullPath(relativePath);
        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        return Task.FromResult<IPartWriter>(LocalPartWriter.Create(target));
    }

    public Task<bool> ExistsAsync(string relativePath, CancellationToken cancellationToken)
    {
        var path = ToFullPath(relativePath);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(File.Exists(path));
    }

    public Task<long?> GetLengthAsync(string relativePath, CancellationToken cancellationToken)
    {
        var file = new FileInfo(ToFullPath(relativePath));
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult<long?>(file.Exists ? file.Length : null);
    }

    public Task<IReadOnlyList<string>> ListAsync(string relativePrefix, CancellationToken cancellationToken)
    {
        ValidatePrefix(relativePrefix);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<string> paths = EnumerateAll(relativePrefix)
            .Where(path => !path.EndsWith(TempSuffix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();
        return Task.FromResult(paths);
    }

    public Task DeleteUncommittedAsync(string relativePrefix, CancellationToken cancellationToken)
    {
        ValidatePrefix(relativePrefix);
        foreach (string path in EnumerateAll(relativePrefix).Where(path => TempNamePattern().IsMatch(path)).ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Delete(ToFileSystemPath(path));
        }

        return Task.CompletedTask;
    }

    public Task DeleteAsync(string relativePath, CancellationToken cancellationToken)
    {
        var path = ToFullPath(relativePath);
        cancellationToken.ThrowIfCancellationRequested();

        // File.Delete ignores a missing file but throws for a missing directory.
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    public async Task WriteSmallFileAsync(string relativePath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        IPartWriter writer = await BeginPartAsync(relativePath, cancellationToken);
        try
        {
            await writer.Stream.WriteAsync(content, cancellationToken);
            await writer.CommitAsync(cancellationToken);
        }
        catch (Exception failure)
        {
            await DisposeAfterFailureAsync(writer, relativePath, failure);
            throw;
        }

        await writer.DisposeAsync();
    }

    /// <remarks>
    /// Writes a temp file beside the target, flushed to disk, then moves it into place without replacing: the move fails
    /// when the target exists (an atomic no-replace rename on NTFS, a hard link on POSIX file systems that support them),
    /// and that failure with the target present is the "already there" answer. Where the file system has neither, .NET
    /// falls back to checking for the target and then renaming, so a race between creators is last-writer-wins.
    /// </remarks>
    public async Task<bool> TryCreateSmallFileAsync(string relativePath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        var target = ToFullPath(relativePath);
        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = $"{target}.{Guid.NewGuid():N}{TempSuffix}";
        bool created;
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous))
            {
                await file.WriteAsync(content, cancellationToken);
#pragma warning disable CA1849 // FlushAsync has no flush-to-disk overload; the synchronous call is the durability barrier.
                file.Flush(flushToDisk: true);
#pragma warning restore CA1849
            }

            created = MoveIfAbsent(temp, target);
        }
        catch (Exception failure)
        {
            DeleteTempAfterFailure(temp, failure);
            throw;
        }

        if (!created)
        {
            File.Delete(temp);
        }

        return created;
    }

    public async Task<byte[]> ReadSmallFileAsync(string relativePath, CancellationToken cancellationToken)
    {
        var path = ToFullPath(relativePath);
        try
        {
            return await File.ReadAllBytesAsync(path, cancellationToken);
        }
        catch (DirectoryNotFoundException exception)
        {
            // A missing parent directory means the same thing as a missing file: nothing was committed there.
            throw new FileNotFoundException($"Could not find run file '{relativePath}'.", path, exception);
        }
    }

    public Task<Stream> OpenReadAsync(string relativePath, CancellationToken cancellationToken)
    {
        var path = ToFullPath(relativePath);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult<Stream>(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan));
    }

    // The temp names this sink and LocalPartWriter give: <target>.<32 hex digits>.tmp.
    [GeneratedRegex(@"\.[0-9a-f]{32}\.tmp\z")]
    private static partial Regex TempNamePattern();

    private static bool MoveIfAbsent(string temp, string target)
    {
        try
        {
            File.Move(temp, target, overwrite: false);
            return true;
        }
        catch (IOException) when (File.Exists(target))
        {
            return false;
        }
    }

    // Discards the part of a failed write; a failure to discard it must not hide the failure that ended the write.
    private static async Task DisposeAfterFailureAsync(IPartWriter writer, string relativePath, Exception failure)
    {
        try
        {
            await writer.DisposeAsync();
        }
        catch (Exception disposeFailure)
        {
            throw new AggregateException($"Writing {relativePath} failed, and so did discarding its temp file.", failure, disposeFailure);
        }
    }

    // Removes the temp file of a failed create; a failure to remove it must not hide the failure that ended the create.
    private static void DeleteTempAfterFailure(string temp, Exception failure)
    {
        try
        {
            File.Delete(temp);
        }
        catch (Exception deleteFailure)
        {
            throw new AggregateException($"Writing {Path.GetFileName(temp)} failed, and so did deleting it.", failure, deleteFailure);
        }
    }

    private static void ValidatePrefix(string relativePrefix)
    {
        ArgumentNullException.ThrowIfNull(relativePrefix);
        if (relativePrefix.Length > 0)
        {
            ValidateSegments(relativePrefix.EndsWith('/') ? relativePrefix[..^1] : relativePrefix, nameof(relativePrefix));
        }
    }

    private static void ValidateSegments(string relativePath, string paramName)
    {
        ArgumentException.ThrowIfNullOrEmpty(relativePath, paramName);
        if (relativePath.Contains('\\') || relativePath.Contains(':'))
        {
            throw new ArgumentException($"Run path '{relativePath}' must use '/' separators and contain no drive or ':'.", paramName);
        }

        foreach (var segment in relativePath.Split('/'))
        {
            if (segment is "" or "." or "..")
            {
                throw new ArgumentException(
                    $"Run path '{relativePath}' must be relative with no empty, '.' or '..' segments.", paramName);
            }
        }
    }

    /// <summary>Every file, temp files included, whose run-relative path starts with <paramref name="relativePrefix"/>.</summary>
    private IEnumerable<string> EnumerateAll(string relativePrefix)
    {
        var lastSlash = relativePrefix.LastIndexOf('/');
        var directory = lastSlash < 0 ? _root : ToFileSystemPath(relativePrefix[..lastSlash]);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        // Only entries whose name starts with the prefix's last segment are walked: a run root can hold millions of parts.
        var namePattern = relativePrefix[(lastSlash + 1)..] + "*";
        return Directory.EnumerateFiles(directory, namePattern)
            .Concat(Directory.EnumerateDirectories(directory, namePattern)
                .SelectMany(child => Directory.EnumerateFiles(child, "*", SearchOption.AllDirectories)))
            .Select(file => Path.GetRelativePath(_root, file).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(path => path.StartsWith(relativePrefix, StringComparison.Ordinal));
    }

    private string ToFullPath(string relativePath)
    {
        ValidateSegments(relativePath, nameof(relativePath));
        if (relativePath.EndsWith(TempSuffix, StringComparison.Ordinal))
        {
            throw new ArgumentException($"Run path '{relativePath}' must not end with '{TempSuffix}'.", nameof(relativePath));
        }

        return ToFileSystemPath(relativePath);
    }

    private string ToFileSystemPath(string relativePath) =>
        Path.Join(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
}
