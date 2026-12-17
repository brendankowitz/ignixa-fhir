// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Running;

/// <summary>
/// This project's <see cref="Ignixa.Tests.Shared.TempDirectory"/>, under <c>cohort-run-tests</c>: a unique directory
/// path, not created, deleted on dispose. It keeps the parameterless constructor the project's tests use.
/// </summary>
internal sealed class TempDirectory : IDisposable
{
    private readonly Ignixa.Tests.Shared.TempDirectory _directory = new("cohort-run-tests");

    public string Path => _directory.Path;

    /// <summary>A path under this directory that does not exist yet.</summary>
    public string Sub(string name) => _directory.Sub(name);

    public void Dispose() => _directory.Dispose();
}