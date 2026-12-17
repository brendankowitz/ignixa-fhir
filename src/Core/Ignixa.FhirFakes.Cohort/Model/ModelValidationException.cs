// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Thrown when a cohort model is invalid. Carries every error found, not just the first, and lists
/// each as a <c>"&lt;path&gt;: &lt;message&gt;"</c> line in <see cref="Exception.Message"/>.
/// </summary>
/// <param name="errors">The errors found; at least one.</param>
public sealed class ModelValidationException(IReadOnlyList<ModelError> errors) : Exception(FormatMessage(errors))
{
    /// <summary>
    /// The errors found, in the order they were detected.
    /// </summary>
    public IReadOnlyList<ModelError> Errors { get; } = [.. errors];

    private static string FormatMessage(IReadOnlyList<ModelError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentOutOfRangeException.ThrowIfZero(errors.Count, nameof(errors));
        return "The cohort model is invalid:\n" + string.Join('\n', errors);
    }
}
