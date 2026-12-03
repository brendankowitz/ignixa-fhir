// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Globalization;
using Ignixa.FhirFakes.Generation;

namespace Ignixa.FhirFakes.Cli.Commands;

/// <summary>
/// The <c>--seed</c> and <c>--reference-time</c> options shared by the generating commands. Output is a pure function
/// of the seed, the reference time and the command's other arguments.
/// </summary>
internal static class GenerationCliOptions
{
    /// <summary>
    /// The option name for the reference instant.
    /// </summary>
    public const string ReferenceTimeName = "--reference-time";

    /// <summary>
    /// Creates <c>--seed</c> with a default of 0, for commands that are reproducible by default.
    /// </summary>
    public static Option<int> CreateSeedOption() => new("--seed")
    {
        Description = "Seed for reproducible generation (default 0); the same seed and arguments produce identical output",
        DefaultValueFactory = _ => 0,
    };

    /// <summary>
    /// Creates <c>--reference-time</c>.
    /// </summary>
    public static Option<string?> CreateReferenceTimeOption() => new(ReferenceTimeName)
    {
        Description = "The instant generated timestamps are computed from, as an ISO 8601 date or date-time (e.g. 2025-06-01 or 2025-06-01T00:00:00Z; no offset means UTC). Default: "
            + FormatInstant(FakeClock.ReferenceTime),
    };

    /// <summary>
    /// Resolves <c>--reference-time</c> to a fixed clock: <see cref="FakeClock.Reference"/> when omitted.
    /// </summary>
    public static bool TryParseClock(string? value, out TimeProvider clock, out string? error)
    {
        error = null;
        clock = FakeClock.Reference;
        if (value is null)
        {
            return true;
        }

        // Exact ISO 8601 forms only: a lenient parse would accept a time without a date and fill in today's date.
        if (DateTimeOffset.TryParseExact(
                value.Trim(),
                ReferenceTimeFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var instant))
        {
            clock = FakeClock.At(instant);
            return true;
        }

        error = $"Invalid {ReferenceTimeName} value '{value}'. Use an ISO 8601 date or date-time, e.g. 2025-06-01 or 2025-06-01T00:00:00Z.";
        return false;
    }

    /// <summary>
    /// Names a run in output file names: <c>seed{seed}</c>, plus <c>-at{instant}</c> when the clock is not the default
    /// reference time, so runs that differ in either never write to the same file.
    /// </summary>
    public static string RunLabel(FakeGenerationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var seed = options.Seed.ToString(CultureInfo.InvariantCulture);
        var instant = options.Clock.GetUtcNow();
        return instant == FakeClock.ReferenceTime
            ? $"seed{seed}"
            : $"seed{seed}-at{instant.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}";
    }

    private static readonly string[] ReferenceTimeFormats =
    [
        "yyyy-MM-dd",
        "yyyy-MM-dd'T'HH:mm",
        "yyyy-MM-dd'T'HH:mm:ss",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd'T'HH:mmK",
        "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
    ];

    private static string FormatInstant(DateTimeOffset instant) =>
        instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
