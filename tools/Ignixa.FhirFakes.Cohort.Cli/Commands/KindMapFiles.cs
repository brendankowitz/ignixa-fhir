// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>Reads <c>--kinds</c> files, turning their problems into one-line <see cref="CommandFailedException"/>s.</summary>
internal static class KindMapFiles
{
    /// <exception cref="CommandFailedException">The file cannot be read or is not a valid kind map; the message names the
    /// file, never its local path.</exception>
    public static async Task<KindMap> ReadAsync(FileInfo file, CancellationToken cancellationToken)
    {
        byte[] json;
        try
        {
            json = await File.ReadAllBytesAsync(file.FullName, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The exception's message would name the local path.
            throw new CommandFailedException(ExitCodes.Error, $"Could not read --kinds {file.Name} ({exception.GetType().Name}).");
        }

        try
        {
            return KindMap.Parse(json);
        }
        catch (ModelValidationException exception)
        {
            throw new CommandFailedException(ExitCodes.Error, $"--kinds {file.Name} is not a valid kind map: {string.Join("; ", exception.Errors)}");
        }
    }
}
