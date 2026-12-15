// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
using Ignixa.FhirFakes.Scenarios.Codes;

namespace Ignixa.FhirFakes.Terminology;

/// <summary>
/// A code and its relative weight in a table drawn with <see cref="Determinism.WeightedChoice{T}"/>. Weights need not sum
/// to 1; a table is normalized when it is drawn.
/// </summary>
/// <remarks>
/// Equality compares <see cref="Code"/> by <see cref="FhirCode"/>'s identity (system and code; the display is ignored)
/// and <see cref="Weight"/> by value, so two entries differing only in display are equal.
/// </remarks>
/// <param name="Code">The coded value.</param>
/// <param name="Weight">The relative weight: finite and at least 0.</param>
/// <exception cref="ArgumentNullException"><paramref name="Code"/> is null, on construction or in a <c>with</c> expression.</exception>
/// <exception cref="ArgumentException"><paramref name="Weight"/> is negative or not finite, on construction or in a <c>with</c> expression.</exception>
public sealed record WeightedCode(FhirCode Code, double Weight)
{
    private readonly FhirCode _code = Validate(Code, nameof(Code));
    private readonly double _weight = Validate(Weight, nameof(Weight));

    /// <summary>The coded value.</summary>
    /// <exception cref="ArgumentNullException">The value initialized is null.</exception>
    public FhirCode Code
    {
        get => _code;
        init => _code = Validate(value, nameof(Code));
    }

    /// <summary>The relative weight: finite and at least 0.</summary>
    /// <exception cref="ArgumentException">The value initialized is negative or not finite.</exception>
    public double Weight
    {
        get => _weight;
        init => _weight = Validate(value, nameof(Weight));
    }

    // paramName is the record's positional name, which both the constructor and the init accessor expose.
    private static FhirCode Validate(FhirCode code, string paramName) => code ?? throw new ArgumentNullException(paramName);

    private static double Validate(double weight, string paramName) =>
        double.IsFinite(weight) && weight >= 0 ? weight : throw new ArgumentException("The weight must be finite and at least 0.", paramName);
}
