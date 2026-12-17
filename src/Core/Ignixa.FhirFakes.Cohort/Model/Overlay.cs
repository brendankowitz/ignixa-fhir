// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// A scenario layer applied to some patients only:
/// <c>{ name, description?, applies: { fraction, when? }, patch?, episodes? }</c>. A patient the overlay selects
/// (<see cref="OverlayApplies"/>) is generated from the base model with <see cref="Patch"/> merged over it (RFC 7396), plus
/// the overlay's <see cref="Episodes"/>; every other patient is generated exactly as without the overlay.
/// </summary>
/// <remarks>
/// <para>
/// The patient skeleton is always sampled from the base model, so a patch must not touch what the skeleton or the facility
/// reference data are built from (<c>population</c>, <c>timeline</c>, <c>topology</c>, <c>canonicals</c>, <c>items.drug</c>,
/// <c>items.compound</c>, <c>modelVersion</c>, <c>flavor</c>): such a patch is rejected rather than half applied. Change those
/// in a model layer (<c>--model</c>, <c>--set</c>) instead.
/// </para>
/// <para>
/// Parsing checks the document on its own; what depends on the model (the <c>losBin</c> predicate, episode lab items and
/// condition codes, the validity of the patched model) is checked by <see cref="Operations.OverlaySelector.Create"/>.
/// </para>
/// </remarks>
internal sealed class Overlay
{
    private const string EmbeddedPrefix = "Ignixa.FhirFakes.Cohort.Resources.overlays.";
    private const string EmbeddedSuffix = ".json";
    private const int MaxNameLength = 64;

    private static readonly string[] OverlayKeys = ["name", "description", "applies", "patch", "episodes"];

    private static readonly string[] ForbiddenSections = ["modelVersion", "flavor", "canonicals", "population", "timeline", "topology"];
    private static readonly string[] ForbiddenItemCatalogs = ["drug", "compound"];

    private static readonly Lazy<IReadOnlyList<string>> Embedded = new(() =>
    [
        .. typeof(Overlay).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(EmbeddedPrefix, StringComparison.Ordinal) && name.EndsWith(EmbeddedSuffix, StringComparison.Ordinal))
            .Select(name => name[EmbeddedPrefix.Length..^EmbeddedSuffix.Length])
            .Order(StringComparer.Ordinal),
    ]);

    private readonly JsonObject _document;
    private readonly JsonObject _patch;

    private Overlay(JsonObject document, string name, string? description, OverlayApplies applies, JsonObject patch, IReadOnlyList<Episode> episodes)
    {
        _document = document;
        Name = name;
        Description = description;
        Applies = applies;
        _patch = patch;
        Episodes = episodes;
    }

    /// <summary>The names of the overlays shipped with the library, in ordinal order.</summary>
    public static IReadOnlyList<string> EmbeddedNames => Embedded.Value;

    /// <summary>Names the overlay: a lower-case letter, then lower-case letters, digits and hyphens; unique within a run.</summary>
    public string Name { get; }

    /// <summary>What the overlay is for, if given; never read by the engine.</summary>
    public string? Description { get; }

    public OverlayApplies Applies { get; }

    /// <summary>A copy of the merge patch applied over the base model for the patients the overlay selects.</summary>
    public JsonObject Patch => (JsonObject)_patch.DeepClone();

    public IReadOnlyList<Episode> Episodes { get; }

    /// <summary>A copy of the overlay document as given; with the other run inputs it identifies the run (plans store it).</summary>
    public JsonObject Document => (JsonObject)_document.DeepClone();

    /// <summary>Loads the shipped overlay named <paramref name="name"/> (one of <see cref="EmbeddedNames"/>).</summary>
    /// <exception cref="ArgumentException">No shipped overlay has that name; the message lists the shipped names.</exception>
    public static Overlay LoadEmbedded(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!EmbeddedNames.Contains(name, StringComparer.Ordinal))
        {
            throw new ArgumentException($"No shipped overlay is named '{name}'; the shipped overlays are: {string.Join(", ", EmbeddedNames)}.", nameof(name));
        }

        string resource = EmbeddedPrefix + name + EmbeddedSuffix;
        using Stream stream = typeof(Overlay).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Embedded resource {resource} is missing from the cohort library.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        Overlay overlay = Parse(bytes.GetBuffer().AsSpan(0, (int)bytes.Length));
        return string.Equals(overlay.Name, name, StringComparison.Ordinal)
            ? overlay
            : throw new InvalidOperationException($"The shipped overlay {resource} is named '{overlay.Name}', not '{name}'.");
    }

    /// <summary>Parses an overlay document from UTF-8 JSON (a leading byte order mark is ignored).</summary>
    /// <exception cref="ModelValidationException">The document is not valid JSON or not a valid overlay; every problem is reported by JSONPath.</exception>
    public static Overlay Parse(ReadOnlySpan<byte> json) => FromDocument(ModelLoader.ReadLayer("overlay", json).Patch);

    /// <summary>Reads an overlay from its document (for example, one stored in a plan); the document is copied.</summary>
    /// <exception cref="ModelValidationException">The document is not a valid overlay; every problem is reported by JSONPath.</exception>
    public static Overlay FromDocument(JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var copy = (JsonObject)document.DeepClone();
        List<ModelError> errors = [];
        OverlayJson.Object(copy, ModelPath.Root, OverlayKeys, errors);

        string? name = ReadName(copy, errors);
        string? description = copy.TryGetPropertyValue("description", out JsonNode? descriptionNode)
            ? OverlayJson.String(descriptionNode, "$.description", errors)
            : null;
        OverlayApplies? applies = OverlayJson.Required(copy, "applies", ModelPath.Root, errors) is { } appliesNode
            ? OverlayApplies.Read(appliesNode, "$.applies", errors)
            : null;
        JsonObject patch = copy.TryGetPropertyValue("patch", out JsonNode? patchNode) ? ReadPatch(patchNode, errors) ?? [] : [];
        List<Episode> episodes = ReadEpisodes(copy, name ?? string.Empty, errors);

        if (errors.Count > 0)
        {
            throw new ModelValidationException(errors);
        }

        return new Overlay(copy, name!, description, applies!, patch, episodes);
    }

    private static string? ReadName(JsonObject document, List<ModelError> errors)
    {
        if (OverlayJson.Required(document, "name", ModelPath.Root, errors) is not { } node || OverlayJson.String(node, "$.name", errors) is not { } name)
        {
            return null;
        }

        bool valid = name.Length <= MaxNameLength
            && char.IsAsciiLetterLower(name[0])
            && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');
        if (!valid)
        {
            errors.Add(new ModelError("$.name", $"'{name}' must start with a lower-case letter and hold only lower-case letters, digits and hyphens (at most {MaxNameLength} characters)."));
            return null;
        }

        return name;
    }

    private static JsonObject? ReadPatch(JsonNode? node, List<ModelError> errors)
    {
        if (node is not JsonObject patch)
        {
            errors.Add(new ModelError("$.patch", "must be an object (a merge patch over the model)."));
            return null;
        }

        foreach (string section in ForbiddenSections.Where(patch.ContainsKey))
        {
            errors.Add(new ModelError(
                ModelPath.Property("$.patch", section),
                $"an overlay cannot patch {section}: patient skeletons and facility reference data always come from the base model, so the change would " +
                "not apply to the overlay's patients. Change it in a model layer (--model or --set) instead."));
        }

        if (patch.TryGetPropertyValue("items", out JsonNode? items) && items is not JsonObject)
        {
            // Null or a non-object replaces the whole items section, items.drug and items.compound included.
            errors.Add(new ModelError(
                "$.patch.items",
                "an overlay cannot delete or replace items wholesale: that would change items.drug and items.compound, which the facility " +
                "medication catalog is generated from once per facility from the base model. Patch individual catalogs instead."));
        }
        else if (items is JsonObject catalogs)
        {
            foreach (string catalog in ForbiddenItemCatalogs.Where(catalogs.ContainsKey))
            {
                errors.Add(new ModelError(
                    ModelPath.Property("$.patch.items", catalog),
                    $"an overlay cannot patch items.{catalog}: the facility medication catalog is generated once per facility from the base model, so " +
                    "orders of the overlay's patients could reference medications it does not hold. Change it in a model layer instead."));
            }
        }

        return patch;
    }

    private static List<Episode> ReadEpisodes(JsonObject document, string overlayName, List<ModelError> errors)
    {
        List<Episode> episodes = [];
        if (!document.TryGetPropertyValue("episodes", out JsonNode? node))
        {
            return episodes;
        }

        if (node is not JsonArray array)
        {
            errors.Add(new ModelError("$.episodes", "must be an array."));
            return episodes;
        }

        for (int i = 0; i < array.Count; i++)
        {
            if (Episode.Read(overlayName, i, array[i], ModelPath.Index("$.episodes", i), errors) is { } episode)
            {
                episodes.Add(episode);
            }
        }

        return episodes;
    }

}
