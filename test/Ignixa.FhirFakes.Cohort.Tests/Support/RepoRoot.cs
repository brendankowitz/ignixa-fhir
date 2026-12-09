// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>
/// The repository root for this project's tests, which reach it through the <c>Support</c> namespace; the walk itself
/// is the shared <see cref="Ignixa.Tests.Shared.RepoRoot"/>.
/// </summary>
internal static class RepoRoot
{
    /// <exception cref="InvalidOperationException">No ancestor of the test output directory holds <c>.git</c>.</exception>
    public static string Find() => Ignixa.Tests.Shared.RepoRoot.Find();
}