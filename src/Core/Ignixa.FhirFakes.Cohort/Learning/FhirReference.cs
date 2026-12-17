// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Text.Json;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Reads the logical id out of FHIR literal references of the form <c>[base/]&lt;Type&gt;/&lt;id&gt;[/_history/&lt;version&gt;]</c>.
/// Other forms (<c>urn:uuid:</c>, contained <c>#id</c>, another type) name no resource of the type.
/// </summary>
internal static class FhirReference
{
    private const string History = "/_history/";
    private const int MaxResourceTypeLength = 64;

    private static readonly SearchValues<char> AsciiLetters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    /// <summary>
    /// Gets the id that <c><paramref name="resource"/>.<paramref name="property"/>.reference</c> names for
    /// <paramref name="resourceType"/>, or <see langword="null"/> when the property is absent or names something else.
    /// </summary>
    public static string? IdOf(JsonElement resource, string property, string resourceType) =>
        resource.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.Object
            ? IdOf(StringProperty(value, "reference"), resourceType)
            : null;

    /// <summary>
    /// Gets the id of the first <paramref name="resourceType"/> that <c><paramref name="resource"/>.<paramref name="property"/></c>
    /// references, whether the property is one Reference or an array of them; <see langword="null"/> when none does.
    /// </summary>
    public static string? FirstIdOf(JsonElement resource, string property, string resourceType)
    {
        if (!resource.TryGetProperty(property, out JsonElement value))
        {
            return null;
        }

        IEnumerable<JsonElement> references = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [value];
        foreach (JsonElement reference in references)
        {
            if (reference.ValueKind == JsonValueKind.Object && IdOf(StringProperty(reference, "reference"), resourceType) is { Length: > 0 } id)
            {
                return id;
            }
        }

        return null;
    }

    /// <summary>
    /// Gets the id <paramref name="reference"/> names for <paramref name="resourceType"/>, or <see langword="null"/>.
    /// </summary>
    public static string? IdOf(string? reference, string resourceType)
    {
        if (reference is null)
        {
            return null;
        }

        int history = reference.IndexOf(History, StringComparison.Ordinal);
        ReadOnlySpan<char> path = history < 0 ? reference : reference.AsSpan(0, history);
        string prefix = resourceType + "/";
        int type = path.LastIndexOf(prefix, StringComparison.Ordinal);
        if (type < 0 || (type > 0 && path[type - 1] != '/'))
        {
            return null;
        }

        ReadOnlySpan<char> id = path[(type + prefix.Length)..];
        return id.IsEmpty || id.Contains('/') ? null : id.ToString();
    }

    /// <summary>
    /// Whether <paramref name="name"/> can name a FHIR resource type: 1 to 64 ASCII letters, the first upper-case.
    /// Anything else is not a resource type, and would be free text if written out.
    /// </summary>
    public static bool IsResourceTypeName(ReadOnlySpan<char> name) =>
        name.Length is > 0 and <= MaxResourceTypeLength && char.IsAsciiLetterUpper(name[0]) && !name.ContainsAnyExcept(AsciiLetters);

    /// <summary>Gets <c><paramref name="element"/>.<paramref name="property"/></c> when it is a string.</summary>
    public static string? StringProperty(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
