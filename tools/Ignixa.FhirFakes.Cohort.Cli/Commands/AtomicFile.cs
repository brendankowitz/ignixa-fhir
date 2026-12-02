// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// Writes a whole file or nothing: the content goes to <c>&lt;file&gt;.tmp</c> beside it, which then replaces the file,
/// so a failure or a kill leaves any previous file intact.
/// </summary>
internal static class AtomicFile
{
    private const string TempSuffix = ".tmp";
    private const string BackupSuffix = ".bak";

    /// <exception cref="CommandFailedException">The file cannot be written; <paramref name="what"/> names it in the message.</exception>
    public static Task WriteAsync(FileInfo file, byte[] content, string what, CancellationToken cancellationToken) =>
        WriteAllAsync([(file, content)], what, cancellationToken);

    /// <summary>
    /// Writes several files that belong together, all or none: every temp file first (cancellation is observed only here),
    /// then a <c>&lt;file&gt;.bak</c> copy of each file that already exists, then every move. When a move fails, the files
    /// already moved are put back (from their backups, or removed when they are new), so the set is never part new and part
    /// old after a failure. Each file replaces its predecessor atomically, so a kill mid-way leaves every file whole, though
    /// the set may then mix new and old.
    /// </summary>
    /// <exception cref="CommandFailedException">A file cannot be written, or cancellation came while temp files remained;
    /// <paramref name="what"/> names the files in the message, which also says what could not be cleaned up, if anything,
    /// without letting that replace the failure.</exception>
    /// <exception cref="OperationCanceledException">Cancelled while writing the temp files, all of which were removed.</exception>
    public static async Task WriteAllAsync(IReadOnlyList<(FileInfo File, byte[] Content)> files, string what, CancellationToken cancellationToken)
    {
        string[] targets = [.. files.Select(entry => entry.File.FullName)];
        bool[] backedUp = new bool[files.Count];
        int moved = 0;
        FileInfo current = files[0].File;
        try
        {
            for (int i = 0; i < files.Count; i++)
            {
                current = files[i].File;
                Directory.CreateDirectory(current.DirectoryName!);
                await File.WriteAllBytesAsync(targets[i] + TempSuffix, files[i].Content, cancellationToken);
            }

            for (int i = 0; i < files.Count; i++)
            {
                current = files[i].File;
                if (File.Exists(targets[i]))
                {
                    File.Copy(targets[i], targets[i] + BackupSuffix, overwrite: true);
                    backedUp[i] = true;
                }
            }

            for (int i = 0; i < files.Count; i++)
            {
                current = files[i].File;
                File.Move(targets[i] + TempSuffix, targets[i], overwrite: true);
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
                            File.Move(targets[file] + BackupSuffix, targets[file], overwrite: true);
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
                    cleanup.Add($"the previous {files[file].File.Name} is kept as {files[file].File.Name}{BackupSuffix}");
                }
            }

            for (int i = 0; i < files.Count; i++)
            {
                RemoveLeftover(targets[i] + TempSuffix);
                if (!keptBackups.Contains(i))
                {
                    RemoveLeftover(targets[i] + BackupSuffix);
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
                    File.Delete(targets[i] + BackupSuffix);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    throw new CommandFailedException(
                        ExitCodes.Error,
                        $"Wrote the {what}, but could not remove the backup {files[i].File.Name}{BackupSuffix} ({exception.GetType().Name}).");
                }
            }
        }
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
