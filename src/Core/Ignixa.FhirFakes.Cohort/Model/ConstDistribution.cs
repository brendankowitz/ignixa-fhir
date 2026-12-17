// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Always returns the same finite value.
/// </summary>
internal sealed class ConstDistribution : IDistribution
{
    private readonly double _value;

    private ConstDistribution(double value) => _value = value;

    public double Sample(double u) => _value;

    /// <summary>
    /// Validates a <c>const</c> spec at <paramref name="path"/>, adding any errors to <paramref name="errors"/>.
    /// </summary>
    /// <returns>The distribution, or <see langword="null"/> when errors were added.</returns>
    public static ConstDistribution? TryCreate(double? value, string path, List<ModelError> errors)
    {
        if (value is not { } finite || !double.IsFinite(finite))
        {
            errors.Add(new ModelError($"{path}.value", "A const distribution requires a finite value."));
            return null;
        }

        return new ConstDistribution(finite);
    }
}
