// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Cli.Running;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Operations;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// Writes a run's import manifest (<see cref="ImportManifestBuilder"/>), for both <c>run</c> (a whole run) and
/// <c>manifest merge</c> (a run made shard by shard), so both write the same bytes for the same parts: one
/// <see cref="RunLayout.ImportManifestFile"/>, or, above <see cref="MaxInputsPerFile"/> inputs, numbered files
/// (<see cref="RunLayout.NumberedImportManifestPath"/>) that are one <c>$import</c> request each.
/// </summary>
internal static class ImportManifestFile
{
    /// <summary>The most inputs one file lists: about 15 MB of JSON, half of the server's default 30 MB request limit.</summary>
    public const int MaxInputsPerFile = 50_000;

    /// <summary>What <c>--url-prefix</c> takes, for the help of the commands that have it.</summary>
    public const string UrlPrefixDescription =
        $"Where $import will read the run root from, used in {RunLayout.ImportManifestFile}: a path relative to the server's storage root " +
        "(such as import/run1, for a server on local blob storage) or an absolute URI without a query or fragment (such as a blob container URL). " +
        "Defaults to the run directory as a file:// URI, which names the parts on this machine but which an Ignixa server cannot import from";

    // Pending JSON bytes at which the writer is flushed to the file, so memory does not grow with the inputs.
    private const int FlushBytes = 64 * 1024;

    /// <summary>
    /// Replaces the run's import manifest with the one of <paramref name="manifests"/> under <paramref name="urlPrefix"/>.
    /// Every earlier import manifest file is removed first, so none outlives the set it belonged to. No file is written when a
    /// shard is compressed or there is no part, since <c>$import</c> takes neither, and none of a numbered set is left when writing
    /// it fails or is cancelled. Says what it did on <paramref name="output"/>.
    /// </summary>
    /// <param name="error">Receives a failure to discard an unfinished file, when writing it failed first.</param>
    /// <param name="maxInputsPerFile">The most inputs one file lists; <see cref="MaxInputsPerFile"/> in production.</param>
    public static async Task WriteAsync(
        IRunSink sink,
        IReadOnlyCollection<ShardManifest> manifests,
        string urlPrefix,
        TextWriter output,
        TextWriter error,
        int maxInputsPerFile,
        CancellationToken cancellationToken)
    {
        await DeleteAsync(sink, cancellationToken);
        if (manifests.Any(manifest => manifest.Compressed))
        {
            await output.WriteLineAsync($"No {RunLayout.ImportManifestFile} written: $import reads only uncompressed {ImportManifestBuilder.InputFormat} parts.");
            return;
        }

        int inputs = manifests.Sum(manifest => manifest.Parts.Count);
        if (inputs == 0)
        {
            await output.WriteLineAsync($"No {RunLayout.ImportManifestFile} written: the run has no parts, and $import needs at least one input.");
            return;
        }

        if (inputs <= maxInputsPerFile)
        {
            await WriteFileAsync(sink, RunLayout.ImportManifestFile, manifests, urlPrefix, error, cancellationToken);
            await output.WriteLineAsync($"Wrote {RunLayout.ImportManifestFile} ({inputs} inputs under {urlPrefix}).");
            return;
        }

        int files = 0;
        try
        {
            foreach (List<ShardManifest> file in Split(manifests, maxInputsPerFile))
            {
                await WriteFileAsync(sink, RunLayout.NumberedImportManifestPath(++files), file, urlPrefix, error, cancellationToken);
            }
        }
        catch (Exception)
        {
            await DeletePartialSetAsync(sink, error);
            throw;
        }

        await output.WriteLineAsync(
            $"Wrote {RunLayout.NumberedImportManifestPath(1)} to {RunLayout.NumberedImportManifestPath(files)} ({inputs} inputs under {urlPrefix}, " +
            $"at most {maxInputsPerFile} each); post each as its own $import request.");
    }

    // Files of an unfinished set look like a whole one, and posting them would import part of the run.
    private static async Task DeletePartialSetAsync(IRunSink sink, TextWriter error)
    {
        try
        {
            await DeleteAsync(sink, CancellationToken.None);
        }
        catch (Exception failure)
        {
            await Cleanup.ReportAsync(error, "Removing the unfinished import manifest set", failure);
        }
    }

    /// <summary>Removes the run's import manifest, whether it is one file or a numbered set.</summary>
    public static async Task DeleteAsync(IRunSink sink, CancellationToken cancellationToken)
    {
        foreach (string path in await sink.ListAsync(RunLayout.ImportManifestPrefix, cancellationToken))
        {
            if (RunLayout.IsImportManifest(path))
            {
                await sink.DeleteAsync(path, cancellationToken);
            }
        }
    }

    /// <summary>The run root on its own machine: a local directory as a <c>file://</c> URI, a remote one without its query.</summary>
    public static string DefaultUrlPrefix(RunLocation location) =>
        location.IsLocal ? new Uri(location.LocalPath!).AbsoluteUri : location.Uri!.GetLeftPart(UriPartial.Path);

    /// <summary>
    /// Refuses a <c>--url-prefix</c> that is neither an absolute URI naming its scheme nor a clean relative path (no root, drive,
    /// backslash, whitespace, or empty, <c>.</c> or <c>..</c> segment), and any with a query or fragment: part paths are
    /// appended to the prefix, and a signature in it would be stored in the manifest, so it is not echoed either.
    /// </summary>
    /// <exception cref="CommandFailedException">With <see cref="ExitCodes.Error"/>.</exception>
    public static void RequireUrlPrefix(string urlPrefix)
    {
        if (urlPrefix.AsSpan().ContainsAny('?', '#'))
        {
            throw new CommandFailedException(
                ExitCodes.Error,
                "--url-prefix must have no query or fragment: each part's path is appended to it, and a signature in it would be stored in the import manifest. " +
                "Give the server its own access to the storage instead.");
        }

        // A bare path such as /runs/a is an implicit file URI on Unix, so the scheme must be written out.
        bool absolute = Uri.TryCreate(urlPrefix, UriKind.Absolute, out Uri? uri) && urlPrefix.StartsWith(uri.Scheme + ":", StringComparison.OrdinalIgnoreCase);
        if (!absolute && !IsCleanRelativePath(urlPrefix.TrimEnd('/')))
        {
            throw new CommandFailedException(
                ExitCodes.Error,
                "--url-prefix must be an absolute URI with a scheme, such as https://account.example.org/container/run, or a relative path with '/' separators and " +
                $"no '.' or '..' segments, such as import/run1 (got '{urlPrefix}').");
        }
    }

    private static bool IsCleanRelativePath(string path) =>
        !path.Any(c => c is '\\' or ':' || char.IsWhiteSpace(c)) && path.Split('/').All(segment => segment is not ("" or "." or ".."));

    /// <summary>
    /// Cuts the parts of <paramref name="manifests"/>, in shard then part order, into runs of <paramref name="maxInputs"/>, each
    /// given as the shard manifests holding those parts.
    /// </summary>
    private static IEnumerable<List<ShardManifest>> Split(IEnumerable<ShardManifest> manifests, int maxInputs)
    {
        List<ShardManifest> file = [];
        int room = maxInputs;
        foreach (ShardManifest manifest in manifests.OrderBy(manifest => manifest.ShardIndex))
        {
            for (int taken = 0; taken < manifest.Parts.Count;)
            {
                PartRecord[] parts = [.. manifest.Parts.Skip(taken).Take(room)];
                file.Add(manifest with { Parts = parts });
                taken += parts.Length;
                room -= parts.Length;
                if (room == 0)
                {
                    yield return file;
                    file = [];
                    room = maxInputs;
                }
            }
        }

        if (file.Count > 0)
        {
            yield return file;
        }
    }

    // The bytes ModelCommand.Indented gives for ImportManifestBuilder.Build, written input by input.
    private static async Task WriteFileAsync(
        IRunSink sink, string path, IReadOnlyCollection<ShardManifest> manifests, string urlPrefix, TextWriter error, CancellationToken cancellationToken)
    {
        IPartWriter file = await sink.BeginPartAsync(path, cancellationToken);
        try
        {
            await using (var json = new Utf8JsonWriter(file.Stream, ModelCommand.IndentedOptions))
            {
                json.WriteStartObject();
                json.WriteString("resourceType", ImportManifestBuilder.ResourceType);
                json.WriteStartArray("parameter");
                foreach (JsonObject parameter in ImportManifestBuilder.Parameters(manifests, urlPrefix))
                {
                    parameter.WriteTo(json);
                    if (json.BytesPending >= FlushBytes)
                    {
                        await json.FlushAsync(cancellationToken);
                    }
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            await file.Stream.WriteAsync("\n"u8.ToArray(), cancellationToken);
            await file.CommitAsync(cancellationToken);
        }
        catch (Exception)
        {
            await Cleanup.DisposeAfterFailureAsync(error, $"Discarding the unfinished {path}", file);
            throw;
        }

        await file.DisposeAsync();
    }
}
