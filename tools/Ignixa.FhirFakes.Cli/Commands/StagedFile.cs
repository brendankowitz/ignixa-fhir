// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cli.Commands;

/// <summary>
/// Writes output files through staging files beside them, so a failed or cancelled write never truncates or partly
/// replaces a file already at the output path.
/// </summary>
internal static class StagedFile
{
    /// <summary>
    /// Writes UTF-8 text (no BOM) with <paramref name="write"/> to a new staging file, then moves it over
    /// <paramref name="path"/>. The staging file is deleted however the call ends unless it was published.
    /// </summary>
    /// <exception cref="OperationCanceledException">Cancelled before publishing; <paramref name="path"/> is unchanged.</exception>
    public static async Task WriteAsync(string path, Func<StreamWriter, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var staged = new List<string>();
        try
        {
            string stagingPath = await StageAsync(path, write, staged, cancellationToken);

            // Disposing the writer flushes without the token, so cancellation is checked once more before publishing.
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(stagingPath, path, overwrite: true);
            staged.Remove(stagingPath);
        }
        finally
        {
            DeleteStagingFiles(staged);
        }
    }

    /// <summary>
    /// Writes UTF-8 text (no BOM) with <paramref name="write"/> to a new file beside <paramref name="path"/> and returns
    /// its path. The file joins <paramref name="owned"/> as soon as this call has created it, so
    /// <see cref="DeleteStagingFiles"/> only ever deletes files this run created.
    /// </summary>
    public static async Task<string> StageAsync(
        string path, Func<StreamWriter, CancellationToken, Task> write, List<string> owned, CancellationToken cancellationToken)
    {
        var stagingPath = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(path))!,
            $".{Path.GetFileName(path)}.{Path.GetRandomFileName()}.tmp");
        await using var stream = new FileStream(stagingPath, FileMode.CreateNew, FileAccess.Write);
        owned.Add(stagingPath);
        await using var writer = new StreamWriter(stream);
        await write(writer, cancellationToken);
        return stagingPath;
    }

    /// <summary>
    /// Deletes staging files that were not published. A failure is reported rather than thrown, so the failure that left
    /// the staging file reaches the caller.
    /// </summary>
    public static void DeleteStagingFiles(List<string> staged)
    {
        foreach (var path in staged)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"⚠  Could not delete staging file {path}: {ex.Message}");
                Environment.ExitCode = 1;
            }
        }
    }
}
