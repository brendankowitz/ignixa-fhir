// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Reads the codings the item learners key catalogs by.
/// </summary>
internal static class FhirCoding
{
    /// <summary>
    /// Gets the first coding of <paramref name="resource"/>.<paramref name="property"/> (a CodeableConcept) with a
    /// non-empty string <c>code</c>, and that coding's <c>display</c> when it is a non-empty string.
    /// </summary>
    public static bool TryFirst(JsonElement resource, string property, out string code, out string? display) =>
        TryFirst(resource, property, readSystem: false, out code, out display, out _);

    /// <summary>
    /// As <see cref="TryFirst(JsonElement, string, out string, out string?)"/>, with that coding's <c>system</c>: the empty
    /// string when it has none (no string <c>system</c>).
    /// </summary>
    public static bool TryFirst(JsonElement resource, string property, out string code, out string? display, out string system) =>
        TryFirst(resource, property, readSystem: true, out code, out display, out system);

    /// <summary>
    /// Gets the first coding of <paramref name="concept"/> (a CodeableConcept) with a non-empty string <c>code</c>, and
    /// that coding's <c>display</c> when it is a non-empty string.
    /// </summary>
    public static bool TryFirstOf(JsonElement concept, out string code, out string? display) =>
        TryFirstOf(concept, readSystem: false, out code, out display, out _);

    private static bool TryFirst(JsonElement resource, string property, bool readSystem, out string code, out string? display, out string system)
    {
        if (resource.TryGetProperty(property, out JsonElement concept))
        {
            return TryFirstOf(concept, readSystem, out code, out display, out system);
        }

        code = string.Empty;
        display = null;
        system = string.Empty;
        return false;
    }

    // The system is decoded only when asked for, so readers keying by code alone allocate no more than before.
    private static bool TryFirstOf(JsonElement concept, bool readSystem, out string code, out string? display, out string system)
    {
        code = string.Empty;
        display = null;
        system = string.Empty;
        if (concept.ValueKind != JsonValueKind.Object
            || !concept.TryGetProperty("coding", out JsonElement codings) || codings.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (JsonElement coding in codings.EnumerateArray())
        {
            if (coding.ValueKind == JsonValueKind.Object && FhirReference.StringProperty(coding, "code") is { Length: > 0 } value)
            {
                code = value;
                display = FhirReference.StringProperty(coding, "display") is { Length: > 0 } text ? text : null;
                system = readSystem ? FhirReference.StringProperty(coding, "system") ?? string.Empty : string.Empty;
                return true;
            }
        }

        return false;
    }
}
