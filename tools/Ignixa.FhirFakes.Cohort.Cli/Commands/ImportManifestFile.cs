// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Operations;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// Writes a run's <see cref="RunLayout.ImportManifestFile"/> (<see cref="ImportManifestBuilder"/>), for both <c>run</c> (a whole run)
/// and <c>manifest merge</c> (a run made shard by shard), so both write the same bytes for the same parts.
/// </summary>
internal static class ImportManifestFile
{
    /// <summary>
    /// Writes the import manifest of <paramref name="manifests"/> under <paramref name="urlPrefix"/>, or, when any shard is
    /// compressed and so cannot be imported, removes any earlier one; either way says which on <paramref name="output"/>.
    /// </summary>
    public static async Task WriteAsync(
        IRunSink sink,
        IReadOnlyCollection<ShardManifest> manifests,
        string urlPrefix,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        if (manifests.Any(manifest => manifest.Compressed))
        {
            await sink.DeleteAsync(RunLayout.ImportManifestFile, cancellationToken);
            await output.WriteLineAsync($"No {RunLayout.ImportManifestFile} written: $import reads only uncompressed {ImportManifestBuilder.InputFormat} parts.");
            return;
        }

        byte[] content = Encoding.UTF8.GetBytes(ModelCommand.Indented(ImportManifestBuilder.Build(manifests, urlPrefix)));
        await sink.WriteSmallFileAsync(RunLayout.ImportManifestFile, content, cancellationToken);
        await output.WriteLineAsync($"Wrote {RunLayout.ImportManifestFile} ({manifests.Sum(manifest => manifest.Parts.Count)} inputs under {urlPrefix}).");
    }

    /// <summary>The run root as $import would reach it: a local directory as a <c>file://</c> URI, a remote one without its query.</summary>
    public static string DefaultUrlPrefix(RunLocation location) =>
        location.IsLocal ? new Uri(location.LocalPath!).AbsoluteUri : location.Uri!.GetLeftPart(UriPartial.Path);

    /// <summary>
    /// Refuses a <c>--url-prefix</c> that is not an absolute URI naming its scheme; a bare path such as <c>/runs/a</c>, which
    /// <see cref="Uri"/> accepts as an implicit file URI on Unix, is not one.
    /// </summary>
    /// <exception cref="CommandFailedException">With <see cref="ExitCodes.Error"/>.</exception>
    public static void RequireAbsoluteUrlPrefix(string urlPrefix)
    {
        if (!Uri.TryCreate(urlPrefix, UriKind.Absolute, out Uri? uri) || !urlPrefix.StartsWith(uri.Scheme + ":", StringComparison.OrdinalIgnoreCase))
        {
            throw new CommandFailedException(
                ExitCodes.Error,
                $"--url-prefix must be an absolute URI with a scheme, such as https://account.example.org/container/run (got '{urlPrefix}').");
        }
    }
}
