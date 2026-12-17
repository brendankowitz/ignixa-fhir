// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Bogus;

namespace Ignixa.FhirFakes;

/// <summary>
/// Generates and validates National Provider Identifiers: ten digits, the first 1 (Type 1, individuals) or 2 (Type 2,
/// organizations), the last a Luhn check digit computed over the first nine with the prefix <c>80840</c>.
/// </summary>
internal static class NpiGenerator
{
    private const string Digits = "0123456789";
    private const string LuhnPrefix = "80840";

    /// <summary>
    /// Generates a valid Type 2 (<paramref name="organization"/>) or Type 1 NPI, drawing its digits from
    /// <paramref name="random"/>.
    /// </summary>
    public static string Generate(bool organization, Randomizer random)
    {
        ArgumentNullException.ThrowIfNull(random);
        var baseNumber = (organization ? "2" : "1") + random.String2(8, Digits);
        return baseNumber + CheckDigit(baseNumber);
    }

    /// <summary>
    /// Returns whether <paramref name="npi"/> is ten ASCII digits ending with a valid check digit, whatever its first
    /// digit.
    /// </summary>
    public static bool HasValidCheckDigit(string? npi) =>
        npi is { Length: 10 }
        && npi.All(char.IsAsciiDigit)
        && npi[9] == CheckDigit(npi[..9]);

    /// <summary>
    /// Returns whether <paramref name="npi"/> is ten ASCII digits starting with 1 or 2 and ending with a valid check
    /// digit.
    /// </summary>
    public static bool Validate(string? npi) =>
        HasValidCheckDigit(npi) && (npi![0] is '1' or '2');

    /// <summary>
    /// Computes the check digit for the first nine digits of an NPI.
    /// </summary>
    public static char CheckDigit(string baseNumber)
    {
        ArgumentNullException.ThrowIfNull(baseNumber);
        var number = LuhnPrefix + baseNumber;
        var sum = 0;

        // Doubling starts at the rightmost given digit, because the check digit will sit to its right.
        var isDoubled = true;
        for (var i = number.Length - 1; i >= 0; i--)
        {
            var digit = number[i] - '0';
            if (isDoubled)
            {
                digit *= 2;
                if (digit > 9)
                {
                    digit -= 9;
                }
            }

            sum += digit;
            isDoubled = !isDoubled;
        }

        return (char)('0' + ((10 - (sum % 10)) % 10));
    }
}
