// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.Tests.Shared;

/// <summary>
/// A unique path under <c>{system temp}/{prefix}</c>, deleted with its contents on dispose. The directory is not created,
/// so a test of code that creates its own output folder can check that it does; tests that need it create it.
/// </summary>
/// <param name="prefix">The folder under the system temp path that groups one test project's directories.</param>
internal sealed class TempDirectory(string prefix) : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), prefix, Guid.NewGuid().ToString("N"));

    /// <summary>A path under this directory that does not exist yet.</summary>
    public string Sub(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // The test never created it.
        }
    }
}