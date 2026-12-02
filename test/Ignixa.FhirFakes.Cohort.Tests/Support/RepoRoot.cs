// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>
/// Locates the repository root (the directory holding <c>All.sln</c>) by walking up from the test
/// output directory, so tests can read source-tree files such as goldens and engine docs.
/// </summary>
internal static class RepoRoot
{
    private const string SolutionFileName = "All.sln";

    public static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, SolutionFileName)))
        {
            dir = dir.Parent;
        }

        return dir?.FullName
            ?? throw new InvalidOperationException(
                $"Could not find repo root: no {SolutionFileName} in any ancestor of {AppContext.BaseDirectory}.");
    }
}
