// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Tests.Shared;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>
/// Locates the repository root (the directory holding <c>All.sln</c>) so tests can read source-tree files such as
/// goldens and engine docs. The walk itself is <see cref="SourceGuard.FindRepoRoot"/>, shared with the Fakes tests.
/// </summary>
internal static class RepoRoot
{
    public static string Find() => SourceGuard.FindRepoRoot();
}