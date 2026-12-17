// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.RegularExpressions;

namespace Ignixa.FhirFakes.Cohort.Cli.Sinks;

/// <summary>
/// Where a run writes its output: a local directory (<see cref="LocalPath"/>, fully qualified) or a
/// remote location (<see cref="Uri"/>). Exactly one of the two is set; create instances with
/// <see cref="Parse"/>.
/// </summary>
internal sealed partial record RunLocation(bool IsLocal, string? LocalPath, Uri? Uri)
{
    /// <summary>
    /// Classifies an <c>--out</c> value. Windows drive paths (<c>C:\runs</c>, <c>C:/runs</c>, bare <c>C:</c>)
    /// and UNC paths (<c>\\server\share</c>) are always local, so a drive letter is never mistaken for a
    /// one-letter URI scheme. Values starting with a scheme of two or more characters followed by
    /// <c>://</c> are URIs; <c>file://</c> URIs without a host are converted to local paths. A scheme of two or more
    /// characters followed by <c>:</c> but not <c>//</c> (<c>https:/x/y</c>, a mistyped URI) is rejected rather than taken
    /// for a local path; such a local path can be given as <c>./https:/x/y</c>. Everything else is a local path resolved
    /// against <paramref name="workingDirectory"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The value is blank, an invalid or malformed URI, or a <c>file://</c> URI with a host.</exception>
    public static RunLocation Parse(string value, string workingDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);

        if (DriveOrUncPattern().IsMatch(value))
        {
            return Local(value, workingDirectory);
        }

        if (!SchemePattern().IsMatch(value))
        {
            if (SchemeWithoutSlashesPattern().IsMatch(value))
            {
                throw new ArgumentException(
                    $"Run location '{value}' starts like a URI but lacks '//' after its scheme; write scheme://..., or ./{value} for a local path.",
                    nameof(value));
            }

            return Local(value, workingDirectory);
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException($"Run location '{value}' is not a valid URI.", nameof(value));
        }

        if (!uri.IsFile)
        {
            return new RunLocation(IsLocal: false, LocalPath: null, Uri: uri);
        }

        if (!string.IsNullOrEmpty(uri.Host))
        {
            throw new ArgumentException(
                $"Run location '{value}' is a file URI with a host, which is not supported; pass the UNC path instead.",
                nameof(value));
        }

        return Local(uri.LocalPath, workingDirectory);
    }

    private static RunLocation Local(string path, string workingDirectory) =>
        new(IsLocal: true, LocalPath: Path.GetFullPath(path, workingDirectory), Uri: null);

    [GeneratedRegex(@"^(?:[A-Za-z]:(?:[\\/]|$)|\\\\)")]
    private static partial Regex DriveOrUncPattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9+.-]+://")]
    private static partial Regex SchemePattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9+.-]+:")]
    private static partial Regex SchemeWithoutSlashesPattern();
}
