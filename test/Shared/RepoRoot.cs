// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.Tests.Shared;

/// <summary>
/// Locates the repository root by walking up from a start directory, defaulting to the test output directory, so tests
/// can read source-tree files such as goldens, docs and the sources a guard scans.
/// </summary>
/// <remarks>
/// The root is the nearest ancestor holding <c>.git</c> as either a directory or a file: in a worktree it is a file
/// holding a <c>gitdir:</c> pointer. A worktree nested inside the main checkout (for example under
/// <c>.claude/worktrees/</c>) therefore resolves to itself; a directory-only check would walk past it to the main
/// checkout's real <c>.git</c> directory and silently read the wrong source tree.
/// </remarks>
internal static class RepoRoot
{
    /// <exception cref="InvalidOperationException">No ancestor of the test output directory holds <c>.git</c>.</exception>
    public static string Find() => Find(AppContext.BaseDirectory);

    /// <exception cref="InvalidOperationException">No ancestor of <paramref name="startDirectory"/> holds <c>.git</c>.</exception>
    public static string Find(string startDirectory)
    {
        var directory = new DirectoryInfo(startDirectory);
        while (directory is not null &&
               !Directory.Exists(Path.Combine(directory.FullName, ".git")) &&
               !File.Exists(Path.Combine(directory.FullName, ".git")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException(
                $"Could not find repo root: no .git file or directory in any ancestor of {startDirectory}.");
    }
}