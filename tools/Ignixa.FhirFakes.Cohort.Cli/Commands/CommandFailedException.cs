// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// Ends a command with <see cref="ExitCode"/> and a one-line message for standard error. Thrown only by command
/// steps that run before anything is written, or after a failure they have already contained.
/// </summary>
/// <param name="exitCode">One of <see cref="ExitCodes"/>, never <see cref="ExitCodes.Ok"/>.</param>
/// <param name="message">What went wrong and, where it helps, what to do instead.</param>
internal sealed class CommandFailedException(int exitCode, string message) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}
