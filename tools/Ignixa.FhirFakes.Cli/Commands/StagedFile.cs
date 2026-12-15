// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cli.Commands;

/// <summary>
/// Writes an output file through a staging file beside it, so a failed or cancelled write never truncates or partly
/// replaces the file already at that path.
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
        var stagingPath = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(path))!,
            $".{Path.GetFileName(path)}.{Path.GetRandomFileName()}.tmp");

        bool created = false;
        bool published = false;
        try
        {
            await using (var stream = new FileStream(stagingPath, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                await using var writer = new StreamWriter(stream);
                await write(writer, cancellationToken);
            }

            // Disposing the writer flushes without the token, so cancellation is checked once more before publishing.
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(stagingPath, path, overwrite: true);
            published = true;
        }
        finally
        {
            if (created && !published)
            {
                DeleteStagingFile(stagingPath);
            }
        }
    }

    // Reported rather than thrown, so the failure that left the staging file reaches the caller.
    private static void DeleteStagingFile(string stagingPath)
    {
        try
        {
            File.Delete(stagingPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"⚠  Could not delete staging file {stagingPath}: {ex.Message}");
            Environment.ExitCode = 1;
        }
    }
}
