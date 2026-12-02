// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// One problem found in a cohort model.
/// </summary>
/// <param name="JsonPath">JSONPath of the offending element, e.g. <c>$.items.lab.2823-3.values.knots[2]</c>.</param>
/// <param name="Message">What is wrong and what is expected.</param>
public sealed record ModelError(string JsonPath, string Message)
{
    /// <summary>
    /// Returns <c>"&lt;path&gt;: &lt;message&gt;"</c>.
    /// </summary>
    public override string ToString() => $"{JsonPath}: {Message}";
}
