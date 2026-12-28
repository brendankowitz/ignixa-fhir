// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.Serialization;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Generation;

public class AmbientGenerationOptionsTests
{
    private static readonly IFhirSchemaProvider Schema = new R4CoreSchemaProvider();

    private static readonly FakeGenerationOptions InvocationOptions = new()
    {
        Seed = 77,
        Clock = FakeClock.At(new DateTimeOffset(2035, 1, 2, 0, 0, 0, TimeSpan.Zero)),
    };

    [Fact]
    public void GivenContextCapturedInsideDisposedScope_WhenBuilderConstructedFromIt_ThenItDoesNotInheritTheInvocation()
    {
        // Arrange
        string outsideAnyScope = BuildPatient();
        string insideScope;
        ExecutionContext captured;
        using (AmbientGenerationOptions.Use(InvocationOptions, "catalog:Test"))
        {
            insideScope = BuildPatient();
            captured = ExecutionContext.Capture()!;
        }

        string? fromCaptured = null;

        // Act
        ExecutionContext.Run(captured, _ => fromCaptured = BuildPatient(), null);

        // Assert
        insideScope.ShouldNotBe(outsideAnyScope);
        fromCaptured.ShouldBe(outsideAnyScope);
    }

    [Fact]
    public void GivenNestedScopeDisposed_WhenBuilderConstructed_ThenOuterScopeApplies()
    {
        // Arrange
        string expected;
        string actual;
        using (AmbientGenerationOptions.Use(InvocationOptions, "catalog:Outer"))
        {
            expected = BuildPatient();

            // Act
            AmbientGenerationOptions.Use(new FakeGenerationOptions { Seed = 5 }, "catalog:Inner").Dispose();
            actual = BuildPatient();
        }

        // Assert
        actual.ShouldBe(expected);
    }

    private static string BuildPatient() =>
        new ScenarioBuilder(Schema).WithPatient(age: 40).Build().Patient!.SerializeToString();
}
