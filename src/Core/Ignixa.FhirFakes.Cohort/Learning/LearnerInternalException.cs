// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Thrown by <see cref="ModelLearner"/> when one of its own components (an analyzer or a census) fails with an exception
/// that is not a data error (<see cref="InvalidDataException"/>, <see cref="System.Text.Json.JsonException"/> or
/// <see cref="FormatException"/>): a defect in the learner rather than a bad corpus line, so it is not reported as one.
/// </summary>
/// <remarks>
/// The message names where the failure happened and the type of <see cref="Exception.InnerException"/>, but never that
/// exception's message, which may quote corpus values. The inner exception, with its stack trace, is always set.
/// </remarks>
public sealed class LearnerInternalException : Exception
{
    /// <param name="location">Where it failed, for example <c>analyzer 'items' observing a.ndjson:12</c>.</param>
    /// <param name="innerException">The component's exception.</param>
    internal LearnerInternalException(string location, Exception innerException)
        : base(FormatMessage(location, innerException), innerException)
    {
    }

    private static string FormatMessage(string location, Exception innerException)
    {
        ArgumentException.ThrowIfNullOrEmpty(location);
        ArgumentNullException.ThrowIfNull(innerException);
        return $"{location} failed with an internal error ({innerException.GetType().Name}).";
    }
}
