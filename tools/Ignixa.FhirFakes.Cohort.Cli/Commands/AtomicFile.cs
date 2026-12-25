// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// Writes a whole file or nothing: the content goes to a temp file beside it, flushed to disk, which then replaces the file,
/// so a failure or a kill leaves any previous file intact. Temp and backup files are <c>&lt;file&gt;.&lt;random&gt;.tmp</c> and
/// <c>.bak</c>, never opened over an existing file, so they are apart from the user's own files and from other writers'.
/// </summary>
internal static class AtomicFile
{
    /// <exception cref="CommandFailedException">The file cannot be written; <paramref name="what"/> names it in the message.</exception>
    public static Task WriteAsync(FileInfo file, byte[] content, string what, CancellationToken cancellationToken) =>
        WriteAllAsync([(file, content)], what, cancellationToken);

    /// <summary>
    /// Writes several files that belong together, all or none: every temp file first (cancellation is observed only here),
    /// then a backup of each file that already exists (but the last, whose move is the final step), then every move. When a
    /// move fails, the files already moved are put back (from their backups, or removed when they are new), so the set is
    /// never part new and part old after a failure. Each file replaces its predecessor atomically, so a kill mid-way leaves
    /// every file whole, though the set may then mix new and old.
    /// </summary>
    /// <exception cref="CommandFailedException">A file cannot be written, or cancellation came while temp files remained;
    /// <paramref name="what"/> names the files in the message, which also says what could not be cleaned up, if anything,
    /// without letting that replace the failure.</exception>
    /// <exception cref="OperationCanceledException">Cancelled while writing the temp files, all of which were removed.</exception>
    public static async Task WriteAllAsync(IReadOnlyList<(FileInfo File, byte[] Content)> files, string what, CancellationToken cancellationToken)
    {
        string[] targets = [.. files.Select(entry => entry.File.FullName)];
        string unique = Guid.NewGuid().ToString("N");
        string[] temps = [.. targets.Select(target => $"{target}.{unique}.tmp")];
        string[] backups = [.. targets.Select(target => $"{target}.{unique}.bak")];
        bool[] backedUp = new bool[files.Count];
        int moved = 0;
        FileInfo current = files[0].File;
        try
        {
            for (int i = 0; i < files.Count; i++)
            {
                current = files[i].File;
                Directory.CreateDirectory(current.DirectoryName!);
                await WriteTempAsync(temps[i], files[i].Content, cancellationToken);
            }

            for (int i = 0; i < files.Count - 1; i++)
            {
                current = files[i].File;
                if (File.Exists(targets[i]))
                {
                    File.Copy(targets[i], backups[i], overwrite: false);
                    backedUp[i] = true;
                }
            }

            for (int i = 0; i < files.Count; i++)
            {
                current = files[i].File;
                File.Move(temps[i], targets[i], overwrite: true);
                moved = i + 1;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            List<string> cleanup = [];
            var keptBackups = new HashSet<int>();
            bool allRestored = true;
            for (int i = 0; i < moved; i++)
            {
                int file = i;
                bool restored = Attempt(
                    () =>
                    {
                        if (backedUp[file])
                        {
                            File.Move(backups[file], targets[file], overwrite: true);
                        }
                        else
                        {
                            File.Delete(targets[file]);
                        }
                    },
                    $"restoring {files[file].File.Name}",
                    cleanup);
                allRestored &= restored;
                if (!restored && backedUp[file])
                {
                    // The backup is then the only copy of the previous file.
                    keptBackups.Add(file);
                    cleanup.Add($"the previous {files[file].File.Name} is kept as {Path.GetFileName(backups[file])}");
                }
            }

            for (int i = 0; i < files.Count; i++)
            {
                RemoveLeftover(temps[i]);
                if (!keptBackups.Contains(i))
                {
                    RemoveLeftover(backups[i]);
                }
            }

            void RemoveLeftover(string path)
            {
                if (File.Exists(path))
                {
                    Attempt(() => File.Delete(path), $"removing {Path.GetFileName(path)}", cleanup);
                }
            }

            string also = cleanup.Count > 0 ? $" Cleaning up also failed ({string.Join("; ", cleanup)})." : string.Empty;
            if (exception is OperationCanceledException)
            {
                if (cleanup.Count == 0)
                {
                    throw;
                }

                throw new CommandFailedException(ExitCodes.Error, $"Cancelled while writing the {what}; nothing was written.{also}");
            }

            // The exception's message would name the absolute path; the file name and the failure's type suffice.
            string outcome = moved == 0 ? "nothing was written"
                : allRestored ? "the files already replaced were restored"
                : "the files already replaced could not all be restored";
            throw new CommandFailedException(ExitCodes.Error, $"Could not write the {what} {current.Name} ({exception.GetType().Name}); {outcome}.{also}");
        }

        for (int i = 0; i < files.Count; i++)
        {
            if (backedUp[i])
            {
                try
                {
                    File.Delete(backups[i]);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    throw new CommandFailedException(
                        ExitCodes.Error,
                        $"Wrote the {what}, but could not remove the backup {Path.GetFileName(backups[i])} ({exception.GetType().Name}).");
                }
            }
        }
    }

    private static async Task WriteTempAsync(string path, byte[] content, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous);
        await file.WriteAsync(content, cancellationToken);
#pragma warning disable CA1849 // FlushAsync has no flush-to-disk overload; the synchronous call is the durability barrier.
        file.Flush(flushToDisk: true);
#pragma warning restore CA1849
    }

    // Runs one cleanup step, recording rather than throwing its failure, so it cannot replace the failure being cleaned up
    // after; returns whether it succeeded.
    private static bool Attempt(Action step, string description, List<string> failures)
    {
        try
        {
            step();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            failures.Add($"{description}: {exception.GetType().Name}");
            return false;
        }
    }
}
