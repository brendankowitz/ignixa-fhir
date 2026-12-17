// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Names the <see cref="ResourceKind"/> of corpus records: <c>{"byProfile":{"&lt;url&gt;":"&lt;KindName&gt;"},
/// "byFile":{"&lt;fileStem&gt;":"&lt;KindName&gt;"}}</c>, both optional. The map is user data (the library compiles in no
/// corpus's profiles or file names) and immutable once parsed.
/// </summary>
public sealed class KindMap
{
    private const string ByProfileProperty = "byProfile";
    private const string ByFileProperty = "byFile";

    private static readonly string[] CompressionExtensions = [".gz"];
    private static readonly string[] DocumentExtensions = [".ndjson", ".jsonl", ".json"];

    private readonly Dictionary<string, ResourceKind> _byProfile;
    private readonly Dictionary<string, ResourceKind> _byFile;

    private KindMap(Dictionary<string, ResourceKind> byProfile, Dictionary<string, ResourceKind> byFile)
    {
        _byProfile = byProfile;
        _byFile = byFile;
    }

    /// <summary>
    /// Parses a kind map from UTF-8 JSON (a leading byte order mark is ignored). Keys are matched exactly and must be
    /// non-empty; values are <see cref="ResourceKindInfo.Name"/>s, case-sensitive.
    /// </summary>
    /// <exception cref="ModelValidationException">The document is not valid JSON or not an object, or has an unknown or
    /// repeated property, or names an unknown kind; every problem is reported, e.g. at <c>$.byFile.&lt;stem&gt;</c> or
    /// <c>$.byProfile['&lt;url&gt;']</c>.</exception>
    public static KindMap Parse(ReadOnlySpan<byte> json)
    {
        if (json.StartsWith("\uFEFF"u8))
        {
            json = json[3..];
        }

        JsonDocument document;
        try
        {
            // A kind map is a small, user-authored file, so one copy is cheaper than reader plumbing.
            document = JsonDocument.Parse(json.ToArray());
        }
        catch (JsonException exception)
        {
            throw Invalid(exception.Path ?? ModelPath.Root, $"The kind map is not valid JSON: {exception.Message}");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw Invalid(ModelPath.Root, "The kind map must be a JSON object.");
            }

            List<ModelError> errors = [];
            Dictionary<string, ResourceKind> byProfile = new(StringComparer.Ordinal);
            Dictionary<string, ResourceKind> byFile = new(StringComparer.Ordinal);
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (JsonProperty section in root.EnumerateObject())
            {
                string path = ModelPath.Property(ModelPath.Root, section.Name);
                Dictionary<string, ResourceKind>? target = section.Name switch
                {
                    ByProfileProperty => byProfile,
                    ByFileProperty => byFile,
                    _ => null,
                };

                if (target is null)
                {
                    errors.Add(new ModelError(path, $"'{section.Name}' is not a kind map property; expected '{ByProfileProperty}' or '{ByFileProperty}'."));
                }
                else if (!seen.Add(section.Name))
                {
                    errors.Add(new ModelError(path, "The property is repeated."));
                }
                else
                {
                    ReadEntries(section.Value, path, target, errors);
                }
            }

            return errors.Count > 0 ? throw new ModelValidationException(errors) : new KindMap(byProfile, byFile);
        }
    }

    /// <summary>
    /// Resolves a record's kind: by <paramref name="profile"/> in <c>byProfile</c> first, then by
    /// <paramref name="sourceFileStem"/> in <c>byFile</c> (exact, case-sensitive). An entry only matches when its kind's
    /// <see cref="ResourceKindInfo.ResourceType"/> is <paramref name="resourceType"/>.
    /// </summary>
    /// <param name="resourceType">The record's <c>resourceType</c>.</param>
    /// <param name="profile">One of the record's <c>meta.profile</c> entries, or <see langword="null"/>. Callers with several
    /// profiles try each with a <see langword="null"/> stem, then the stem alone, so any profile outranks the file.</param>
    /// <param name="sourceFileStem">The stem of the record's source (see <see cref="CorpusRecord.SourceName"/>), or
    /// <see langword="null"/>.</param>
    /// <param name="kind">The resolved kind.</param>
    public bool TryResolve(string resourceType, string? profile, string? sourceFileStem, out ResourceKind kind)
    {
        ArgumentNullException.ThrowIfNull(resourceType);
        return TryMatch(_byProfile, profile, resourceType, out kind) || TryMatch(_byFile, sourceFileStem, resourceType, out kind);
    }

    /// <summary>
    /// Builds the map that recognizes the engine's own output under <paramref name="model"/>: every kind by the profile
    /// the engine writes for it.
    /// </summary>
    /// <exception cref="ModelValidationException">The model's canonicals lack a profile, or give two kinds the same
    /// profile, so their resources could not be told apart.</exception>
    internal static KindMap ForEngine(EffectiveModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var shapes = CohortShapes.FromCanonicals(model.Model.Canonicals);
        Dictionary<string, ResourceKind> byProfile = new(StringComparer.Ordinal);
        List<ModelError> errors = [];
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            string profile = shapes.ProfileOf(info.Kind);
            if (!byProfile.TryAdd(profile, info.Kind))
            {
                errors.Add(new ModelError(
                    ModelPath.Property(ModelPath.Root, "canonicals"),
                    $"Kinds {ResourceKinds.Get(byProfile[profile]).Name} and {info.Name} share profile '{profile}', so a learner cannot tell their resources apart."));
            }
        }

        return errors.Count > 0 ? throw new ModelValidationException(errors) : new KindMap(byProfile, new(StringComparer.Ordinal));
    }

    /// <summary>
    /// Returns the stem a <see cref="CorpusRecord.SourceName"/> is matched by in <c>byFile</c>: its last path segment
    /// (after <c>/</c> or <c>\</c>) without a trailing <c>.gz</c> and then <c>.ndjson</c>, <c>.jsonl</c> or <c>.json</c>.
    /// </summary>
    internal static string FileStemOf(string sourceName)
    {
        ArgumentNullException.ThrowIfNull(sourceName);
        ReadOnlySpan<char> stem = sourceName.AsSpan(sourceName.AsSpan().LastIndexOfAny('/', '\\') + 1);
        stem = WithoutExtension(stem, CompressionExtensions);
        stem = WithoutExtension(stem, DocumentExtensions);
        return stem.ToString();
    }

    private static bool TryMatch(Dictionary<string, ResourceKind> entries, string? key, string resourceType, out ResourceKind kind)
    {
        if (key is not null
            && entries.TryGetValue(key, out kind)
            && string.Equals(ResourceKinds.Get(kind).ResourceType, resourceType, StringComparison.Ordinal))
        {
            return true;
        }

        kind = default;
        return false;
    }

    private static void ReadEntries(JsonElement section, string path, Dictionary<string, ResourceKind> target, List<ModelError> errors)
    {
        if (section.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new ModelError(path, "Must be an object mapping keys to kind names."));
            return;
        }

        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (JsonProperty entry in section.EnumerateObject())
        {
            string entryPath = ModelPath.Property(path, entry.Name);
            if (entry.Name.Length == 0)
            {
                errors.Add(new ModelError(entryPath, "Keys must be non-empty."));
            }
            else if (!keys.Add(entry.Name))
            {
                errors.Add(new ModelError(entryPath, "The key is repeated."));
            }
            else if (entry.Value.ValueKind != JsonValueKind.String)
            {
                errors.Add(new ModelError(entryPath, $"Must be a kind name string; expected one of {KindNames()}."));
            }
            else if (!ResourceKinds.TryGetByName(entry.Value.GetString()!, out ResourceKindInfo? info))
            {
                errors.Add(new ModelError(entryPath, $"'{entry.Value.GetString()}' is not a resource kind; expected one of {KindNames()}."));
            }
            else
            {
                target.Add(entry.Name, info.Kind);
            }
        }
    }

    private static ReadOnlySpan<char> WithoutExtension(ReadOnlySpan<char> name, string[] extensions)
    {
        foreach (string extension in extensions)
        {
            if (name.Length > extension.Length && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                return name[..^extension.Length];
            }
        }

        return name;
    }

    private static string KindNames() => string.Join(", ", ResourceKinds.All.Select(info => info.Name));

    private static ModelValidationException Invalid(string path, string message) => new([new ModelError(path, message)]);
}
