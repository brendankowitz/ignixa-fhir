// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Runtime.ExceptionServices;

namespace Ignixa.FhirFakes.Cohort.Cli.Running;

/// <summary>
/// Releases resources so that a release failure never replaces the failure a user needs to see: the first failure is
/// the one that propagates, and every later one is reported on standard error rather than dropped.
/// </summary>
internal static class Cleanup
{
    /// <summary>
    /// Disposes each resource after work has already failed. Every disposal is attempted; each disposal failure is reported
    /// on <paramref name="error"/>, and none is thrown, so the caller rethrows its own failure (with <c>throw;</c>).
    /// </summary>
    /// <param name="context">What the disposal does, for the report: for example <c>Discarding shard 3's unfinished parts</c>.</param>
    public static async Task DisposeAfterFailureAsync(TextWriter error, string context, params IAsyncDisposable?[] resources)
    {
        foreach (IAsyncDisposable? resource in resources)
        {
            if (resource is null)
            {
                continue;
            }

            try
            {
                await resource.DisposeAsync();
            }
            catch (Exception failure)
            {
                await ReportAsync(error, context, failure);
            }
        }
    }

    /// <summary>
    /// Disposes each resource in order when no failure is pending: the first disposal failure propagates, after the
    /// remaining resources have been disposed as by <see cref="DisposeAfterFailureAsync"/>.
    /// </summary>
    public static async Task DisposeAllAsync(TextWriter error, string context, params IAsyncDisposable?[] resources)
    {
        for (int i = 0; i < resources.Length; i++)
        {
            if (resources[i] is not { } resource)
            {
                continue;
            }

            try
            {
                await resource.DisposeAsync();
            }
            catch (Exception failure)
            {
                ExceptionDispatchInfo first = ExceptionDispatchInfo.Capture(failure);
                await DisposeAfterFailureAsync(error, context, resources[(i + 1)..]);
                first.Throw();
            }
        }
    }

    /// <summary>Reports a cleanup failure that a more important failure is being propagated in place of.</summary>
    public static Task ReportAsync(TextWriter error, string context, Exception failure) =>
        error.WriteLineAsync($"{context} also failed ({failure.GetType().Name}: {failure.Message}); reporting the earlier failure instead.");
}
