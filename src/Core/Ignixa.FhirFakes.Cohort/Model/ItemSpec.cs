// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// One measured item: how it is labelled and how its values are distributed.
/// </summary>
public sealed record ItemSpec
{
    /// <summary>Display text of the code.</summary>
    public string Display { get; init; } = null!;

    /// <summary>UCUM unit code of the value.</summary>
    public string Unit { get; init; } = null!;

    /// <summary>Decimal places values are rounded to when written, 0 to 18; default 0.</summary>
    public int Decimals { get; init; }

    /// <summary>Value distribution (numeric).</summary>
    public DistributionSpec Values { get; init; } = null!;

    /// <summary>Lower end of the reference range, if any.</summary>
    public double? ReferenceLow { get; init; }

    /// <summary>Upper end of the reference range, if any; not below <see cref="ReferenceLow"/>.</summary>
    public double? ReferenceHigh { get; init; }

    /// <summary>
    /// The code system the code belongs to (an absolute URI, not the model's <c>canonicals.localCodeSystem</c>), or
    /// <see langword="null"/> (the default) for the catalog's standard system.
    /// </summary>
    public string? System { get; init; }
}
