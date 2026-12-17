// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.Tests.Shared;

/// <summary>
/// Scans C# sources for banned APIs. Linked into each test project that guards a source tree, so each project keeps
/// its own rules as data and shares only the mechanism. All paths are relative to the repository root (see
/// <see cref="RepoRoot"/>) with <c>/</c> separators.
/// </summary>
internal static class SourceGuard
{
    /// <summary>
    /// Returns one <c>path:line: name</c> entry per banned match in the <c>*.cs</c> files under
    /// <paramref name="directories"/>, outside <c>bin</c> and <c>obj</c>. Lines that are wholly comments are skipped, so
    /// documentation may name a banned API while code may not. The result also reports a directory with no sources and
    /// an exemption naming no scanned file, so a mistyped path cannot silently pass the guard.
    /// </summary>
    public static IReadOnlyList<string> FindOffenders(IReadOnlyCollection<BannedApi> banned, params string[] directories)
    {
        string root = RepoRoot.Find();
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

