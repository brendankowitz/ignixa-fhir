// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.RegularExpressions;

namespace Ignixa.Tests.Shared;

/// <summary>
/// Scans C# sources for banned APIs. Linked into each test project that guards a source tree, so each project keeps
/// its own rules as data and shares only the mechanism. All paths are relative to the repository root (the directory
/// holding <c>All.sln</c>) with <c>/</c> separators.
/// </summary>
internal static class SourceGuard
{
    private const string SolutionFileName = "All.sln";

    /// <exception cref="InvalidOperationException">No ancestor of the test output directory holds <c>All.sln</c>.</exception>
    public static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, SolutionFileName)))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException(
                $"Could not find repo root: no {SolutionFileName} in any ancestor of {AppContext.BaseDirectory}.");
    }

    /// <summary>
    /// Returns one <c>path:line: name</c> entry per banned match in the <c>*.cs</c> files under
    /// <paramref name="directories"/>, outside <c>bin</c> and <c>obj</c>. Lines that are wholly comments are skipped, so
    /// documentation may name a banned API while code may not. The result also reports a directory with no sources and
    /// an exemption naming no scanned file, so a mistyped path cannot silently pass the guard.
    /// </summary>
    public static IReadOnlyList<string> FindOffenders(IReadOnlyCollection<BannedApi> banned, params string[] directories)
    {
        string root = FindRepoRoot();
        List<string> offenders = [];
        HashSet<string> scanned = new(StringComparer.Ordinal);
        foreach (string directory in directories)
        {
            List<string> files =
            [
                .. Directory
                    .EnumerateFiles(Path.Combine(root, directory), "*.cs", SearchOption.AllDirectories)
                    .Where(file => !IsBuildOutput(Path.GetRelativePath(Path.Combine(root, directory), file)))
                    .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/')),
            ];
            if (files.Count == 0)
            {
                offenders.Add($"{directory}: no C# sources; the scan path may be wrong");
            }

            foreach (string file in files)
            {
                scanned.Add(file);
                string[] lines = File.ReadAllLines(Path.Combine(root, file));
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    offenders.AddRange(banned
                        .Where(api => api.Pattern.IsMatch(lines[i]) && !string.Equals(file, api.ExemptFile, StringComparison.Ordinal))
                        .Select(api => $"{file}:{i + 1}: {api.Name}"));
                }
            }
        }

        offenders.AddRange(banned
            .Where(api => api.ExemptFile is not null && !scanned.Contains(api.ExemptFile))
            .Select(api => $"{api.ExemptFile}: the {api.Name} exemption names no scanned file"));
        return offenders;
    }

    private static bool IsBuildOutput(string relativePath) =>
        relativePath
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => segment is "bin" or "obj");
}

/// <summary>
/// An API a source guard bans, matched per line; <see cref="ExemptFile"/> is the one repo-relative file allowed to use it.
/// </summary>
internal sealed record BannedApi(string Name, Regex Pattern, string? ExemptFile = null)
{
    /// <summary>
    /// Bans <paramref name="literal"/> verbatim. A <c>Math</c> member is matched only when <c>Math</c> is not the tail of
    /// a longer identifier, so the deterministic <c>DeterministicMath.Log</c> is allowed while <c>Math.Log</c> and
    /// <c>System.Math.Log</c> are not.
    /// </summary>
    public static BannedApi Literal(string literal, string? exemptFile = null) =>
        Matching(literal, literal.StartsWith("Math", StringComparison.Ordinal) ? @"(?<!\w)" + Regex.Escape(literal) : Regex.Escape(literal), exemptFile);

    /// <summary>Bans lines matching <paramref name="pattern"/>, a culture-invariant regular expression.</summary>
    public static BannedApi Matching(string name, string pattern, string? exemptFile = null) =>
        new(name, new Regex(pattern, RegexOptions.CultureInvariant), exemptFile);
}