// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

/// <summary>
/// A command output that records whether the first line was written only after the caller had the command's task back. The first
/// write waits for <see cref="CallerReturned"/>, briefly, so a command that works synchronously is told apart without a race.
/// </summary>
internal sealed class CallerReturnedWriter : StringWriter
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly ManualResetEventSlim _returned = new();

    /// <summary>Whether the first line came after <see cref="CallerReturned"/>; null before any line.</summary>
    public bool? WroteAfterReturn { get; private set; }

    /// <summary>Says the invoking call has returned.</summary>
    public void CallerReturned() => _returned.Set();

    public override Task WriteLineAsync(string? value)
    {
        WroteAfterReturn ??= _returned.Wait(Patience);
        return base.WriteLineAsync(value);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _returned.Dispose();
        }

        base.Dispose(disposing);
    }
}
