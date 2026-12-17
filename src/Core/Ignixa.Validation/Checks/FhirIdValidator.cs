// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;

namespace Ignixa.Validation.Checks;

/// <summary>
/// Validates FHIR resource ID values against the character set <c>[A-Za-z0-9\-\.]</c>
/// and a configurable maximum length (defaulting to 64 per the FHIR specification).
/// </summary>
internal static class FhirIdValidator
{
    private static readonly SearchValues<char> ValidIdCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-.");

    /// <summary>
    /// Returns true if <paramref name="value"/> is a valid FHIR ID of length 1..<paramref name="maxLength"/>.
    /// </summary>
    public static bool IsValid(ReadOnlySpan<char> value, int maxLength)
    {
        return value.Length >= 1
            && value.Length <= maxLength
            && !value.ContainsAnyExcept(ValidIdCharacters);
    }
}
