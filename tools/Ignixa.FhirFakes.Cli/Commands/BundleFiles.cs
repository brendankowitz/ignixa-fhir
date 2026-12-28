// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Models;
using Ignixa.Serialization;

namespace Ignixa.FhirFakes.Cli.Commands;

/// <summary>
/// Writes the bundles produced by <c>scenario</c> and <c>workflow</c>.
/// </summary>
internal static class BundleFiles
{
    /// <summary>
    /// Writes <paramref name="bundle"/> as indented JSON to <c>{fhirVersion}-{kind}-{scenarioId}-{bundle id}.json</c> in
    /// <paramref name="outFolder"/> and returns that path. The bundle id hashes the bundle's contents, so a rerun
    /// overwrites its own file and any other run writes a new one. The write is staged, so a failed or cancelled
    /// rerun leaves the earlier file unchanged.
    /// </summary>
    public static async Task<string> WriteAsync(
        Bundle bundle,
        string outFolder,
        string fhirVersion,
        string kind,
        string scenarioId,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(outFolder, $"{fhirVersion}-{kind}-{scenarioId}-{bundle.Id}.json");
        var json = bundle.SerializeToString(pretty: true);
        await StagedFile.WriteAsync(path, (writer, ct) => writer.WriteAsync(json.AsMemory(), ct), cancellationToken);
        return path;
    }
}
