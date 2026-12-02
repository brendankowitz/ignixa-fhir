// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Cli.Sinks;

/// <summary>Creates the sink for a parsed run location.</summary>
internal static class RunSinkFactory
{
    /// <exception cref="NotSupportedException">The location is a URI whose scheme has no sink yet.</exception>
    public static IRunSink Create(RunLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);

        return location switch
        {
            { IsLocal: true, LocalPath: { } path } => new LocalFileSink(path),

            // Only the scheme is echoed: the rest of a remote URI may carry credentials (e.g. a SAS query).
            { IsLocal: false, Uri: { } uri } => throw new NotSupportedException(
                $"Unsupported run location scheme '{uri.Scheme}'; only local paths are supported."),
            _ => throw new ArgumentException("Run location must have a local path or a URI; use RunLocation.Parse.", nameof(location)),
        };
    }
}
