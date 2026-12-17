// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirFakes.Builders;
using Ignixa.Serialization;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Builders;

public class PendingPatientSeedTests
{
    private static readonly IFhirSchemaProvider Schema = new R4CoreSchemaProvider();

    [Fact]
    public void GivenActiveScope_WhenBuilderConstructed_ThenItIsSeeded()
    {
        // Arrange
        PatientBuilder builder;

        // Act
        using (PendingPatientSeed.Use(() => 17))
        {
            builder = new PatientBuilder(Schema);
        }

        // Assert
        builder.IsSeeded.ShouldBeTrue();
    }

    [Fact]
    public void GivenContextCapturedInsideDisposedScope_WhenBuilderConstructedFromIt_ThenItIsNotSeeded()
    {
        // Arrange
        ExecutionContext captured;
        using (PendingPatientSeed.Use(() => 17))
        {
            captured = ExecutionContext.Capture()!;
        }

        PatientBuilder? builder = null;

        // Act
        ExecutionContext.Run(captured, _ => builder = new PatientBuilder(Schema), null);

        // Assert
        builder.ShouldNotBeNull().IsSeeded.ShouldBeFalse();
    }

    [Fact]
    public void GivenNestedScopeDisposed_WhenBuilderConstructed_ThenOuterScopeSeedsIt()
    {
        // Arrange
        string expected = new PatientBuilder(Schema).WithSeed(17).WithAge(40).Build().SerializeToString();
        PatientBuilder builder;

        // Act
        using (PendingPatientSeed.Use(() => 17))
        {
            PendingPatientSeed.Use(() => 23).Dispose();
            builder = new PatientBuilder(Schema);
        }

        // Assert
        builder.WithAge(40).Build().SerializeToString().ShouldBe(expected);
    }
}
