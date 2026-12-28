// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirFakes.Generation;
using Ignixa.Serialization.TestSupport;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Determinism;

public class SchemaBasedFhirResourceFakerClockTests
{
    private static readonly IFhirSchemaProvider Schema = new R4CoreSchemaProvider();

    private static readonly DateTimeOffset Instant = new(2031, 7, 4, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void GivenClockConstructorArgument_WhenGenerated_ThenSameOutputAsInitializedClock()
    {
        // Arrange
        var initialized = new SchemaBasedFhirResourceFaker(Schema, 5) { Clock = FakeClock.At(Instant) };
        var constructed = new SchemaBasedFhirResourceFaker(Schema, 5, FakeClock.At(Instant));

        // Act
        string expected = initialized.Generate("Encounter").MutableNode().ToJsonString();
        string actual = constructed.Generate("Encounter").MutableNode().ToJsonString();

        // Assert
        constructed.Clock.GetUtcNow().ShouldBe(Instant);
        actual.ShouldBe(expected);
    }

    [Fact]
    public void GivenNullClock_WhenInitialized_ThenThrowsArgumentNullException() =>
        Should.Throw<ArgumentNullException>(() => new SchemaBasedFhirResourceFaker(Schema, 5) { Clock = null! });

    [Fact]
    public void GivenNullClock_WhenConstructed_ThenThrowsArgumentNullExceptionNamingIt() =>
        Should.Throw<ArgumentNullException>(() => new SchemaBasedFhirResourceFaker(Schema, 5, null!)).ParamName.ShouldBe("clock");

    [Fact]
    public void GivenNullSchemaProvider_WhenConstructedByAnyConstructor_ThenThrowsArgumentNullExceptionNamingIt()
    {
        Should.Throw<ArgumentNullException>(() => new SchemaBasedFhirResourceFaker(null!)).ParamName.ShouldBe("schemaProvider");
        Should.Throw<ArgumentNullException>(() => new SchemaBasedFhirResourceFaker(null!, 5)).ParamName.ShouldBe("schemaProvider");
        Should.Throw<ArgumentNullException>(() => new SchemaBasedFhirResourceFaker(null!, 5, FakeClock.Reference)).ParamName.ShouldBe("schemaProvider");
    }
}