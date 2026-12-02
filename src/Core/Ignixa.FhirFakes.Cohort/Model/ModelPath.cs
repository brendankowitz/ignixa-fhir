// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Globalization;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Builds JSONPath strings in the exact style System.Text.Json uses for <c>JsonException.Path</c>,
/// so validation errors and deserialization errors point at elements the same way.
/// </summary>
internal static class ModelPath
{
    public const string Root = "$";

    // The characters that make System.Text.Json write a property as ['name'] rather than .name.
    private static readonly SearchValues<char> BracketedPathCharacters = SearchValues.Create(
        ['.', ' ', '\'', '/', '"', '[', ']', '(', ')', '\t', '\n', '\r', '\f', '\b', '\\', '\u0085', '\u2028', '\u2029']);

    public static string Property(string parent, string name) =>
        name.AsSpan().IndexOfAny(BracketedPathCharacters) >= 0 ? $"{parent}['{name}']" : $"{parent}.{name}";

    public static string Index(string parent, int index) => string.Create(CultureInfo.InvariantCulture, $"{parent}[{index}]");
}
