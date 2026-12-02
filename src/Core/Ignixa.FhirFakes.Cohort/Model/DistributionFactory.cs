// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Builds distributions from their model specs, reporting every problem found at its JSONPath.
/// </summary>
internal static class DistributionFactory
{
    public const string ConstFamily = "const";

    public const string QuantilesFamily = "quantiles";

    public const string MixtureFamily = "mixture";

    public const string CategoricalFamily = "categorical";

    private const string MissingFamilyMessage = "A distribution requires a family.";

    /// <summary>
    /// Builds a numeric distribution (<c>const</c>, <c>quantiles</c> or <c>mixture</c>) from the spec at <paramref name="jsonPath"/>.
    /// </summary>
    /// <exception cref="ModelValidationException">The spec is invalid; every error found is reported.</exception>
    public static IDistribution Create(DistributionSpec spec, string jsonPath)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(jsonPath);
        List<ModelError> errors = [];
        return TryCreate(spec, jsonPath, errors) ?? throw new ModelValidationException(errors);
    }

    /// <summary>
    /// Builds a <c>categorical</c> distribution from the spec at <paramref name="jsonPath"/>.
    /// </summary>
    /// <exception cref="ModelValidationException">The spec is invalid; every error found is reported.</exception>
    public static ICategoricalDistribution CreateCategorical(DistributionSpec spec, string jsonPath)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(jsonPath);
        List<ModelError> errors = [];
        return TryCreateCategorical(spec, jsonPath, errors) ?? throw new ModelValidationException(errors);
    }

    /// <summary>
    /// Builds a numeric distribution, adding every error found to <paramref name="errors"/>; used for nesting.
    /// </summary>
    /// <returns>The distribution, or <see langword="null"/> when errors were added.</returns>
    internal static IDistribution? TryCreate(DistributionSpec spec, string path, List<ModelError> errors) => spec.Family switch
    {
        ConstFamily => ConstDistribution.TryCreate(spec.Value, path, errors),
        QuantilesFamily => QuantileDistribution.TryCreate(spec.Knots, path, errors),
        MixtureFamily => MixtureDistribution.TryCreate(spec.Components, path, errors),
        _ => AddFamilyError(spec.Family, path, errors),
    };

    /// <summary>
    /// Builds a <c>categorical</c> distribution, adding every error found to <paramref name="errors"/>.
    /// </summary>
    /// <returns>The distribution, or <see langword="null"/> when errors were added.</returns>
    internal static ICategoricalDistribution? TryCreateCategorical(DistributionSpec spec, string path, List<ModelError> errors)
    {
        switch (spec.Family)
        {
            case CategoricalFamily:
                return CategoricalDistribution.TryCreate(spec.Weights, path, errors);
            case null:
                errors.Add(new ModelError(path, MissingFamilyMessage));
                return null;
            default:
                errors.Add(new ModelError(path, $"Expected family '{CategoricalFamily}' but found '{spec.Family}'."));
                return null;
        }
    }

    private static IDistribution? AddFamilyError(string? family, string path, List<ModelError> errors)
    {
        string message = family switch
        {
            null => MissingFamilyMessage,
            CategoricalFamily => $"Family '{CategoricalFamily}' picks keys, not numbers; expected '{ConstFamily}', '{QuantilesFamily}' or '{MixtureFamily}'.",
            _ => $"Unknown family '{family}'; expected '{ConstFamily}', '{QuantilesFamily}', '{MixtureFamily}' or '{CategoricalFamily}'.",
        };
        errors.Add(new ModelError(path, message));
        return null;
    }
}
