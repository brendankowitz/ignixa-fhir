// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

public class R4ValidatorTests
{
    private const string Observation =
        "\"resourceType\":\"Observation\",\"status\":\"final\",\"code\":{\"text\":\"x\"},\"subject\":{\"reference\":\"Patient/1\"}";

    [Fact]
    public void GivenAValidResource_WhenValidated_ThenNoErrors() =>
        Errors("{" + Observation + ",\"valueQuantity\":{\"value\":1,\"system\":\"http://unitsofmeasure.org\",\"code\":\"mg\"}}").ShouldBeEmpty();

    [Theory]
    [InlineData("obs-6", ",\"valueString\":\"x\",\"dataAbsentReason\":{\"text\":\"not performed\"}")]
    [InlineData("qty-3", ",\"valueQuantity\":{\"value\":1,\"code\":\"mg\"}")]
    [InlineData("obs-3", ",\"valueString\":\"x\",\"referenceRange\":[{\"type\":{\"text\":\"normal\"}}]")]
    [InlineData("per-1", ",\"valuePeriod\":{\"start\":\"2090-01-02T00:00:00Z\",\"end\":\"2090-01-01T00:00:00Z\"}")]
    public void GivenAResourceBreakingAnInvariant_WhenValidated_ThenTheInvariantIsReported(string invariant, string members) =>
        Errors("{" + Observation + members + "}").ShouldContain(error => error.Contains(invariant, StringComparison.Ordinal));

    private static IReadOnlyList<string> Errors(string json) => R4Validator.Errors(Encoding.UTF8.GetBytes(json));
}
