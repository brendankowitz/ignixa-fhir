// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Learning;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>Reports a learner defect (<see cref="LearnerInternalException"/>) on standard error, distinct from a bad corpus line.</summary>
internal static class InternalErrorReport
{
    /// <summary>
    /// Writes <c>internal error: &lt;Type&gt;</c> with where it happened, then the inner exception's stack trace. Never the
    /// inner exception's message, which may quote corpus values.
    /// </summary>
    public static async Task<int> WriteAsync(TextWriter error, LearnerInternalException exception)
    {
        Exception inner = exception.InnerException!;
        await error.WriteLineAsync(
            $"internal error: {inner.GetType().Name}. {exception.Message} This is a defect of the learner, not of the input; please report it with this stack trace:");
        await error.WriteLineAsync(inner.StackTrace);
        return ExitCodes.Error;
    }
}
