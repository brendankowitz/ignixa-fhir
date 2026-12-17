// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Cli.Sinks;

/// <summary>
/// An in-progress output file. Bytes written to <see cref="Stream"/> become visible at the target path
/// only after <see cref="CommitAsync"/>; disposing without a successful commit discards them. Not thread-safe.
/// </summary>
internal interface IPartWriter : IAsyncDisposable
{
    /// <summary>
    /// Write-only stream for the part's bytes. Callers may dispose it (for example via a wrapping
    /// compression stream) before committing; the writer still owns the underlying file.
    /// </summary>
    Stream Stream { get; }

    /// <summary>Atomically publishes the written bytes; callable once.</summary>
    /// <exception cref="InvalidOperationException">The part was already committed.</exception>
    Task<PartCommit> CommitAsync(CancellationToken cancellationToken);
}
