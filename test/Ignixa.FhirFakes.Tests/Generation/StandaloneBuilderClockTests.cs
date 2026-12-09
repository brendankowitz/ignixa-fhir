// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirFakes.Builders;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Serialization.TestSupport;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Generation;

/// <summary>
/// Standalone builders stay unique per build unless seeded, but their timestamps come from an injectable clock that
/// defaults to <see cref="FakeClock.Reference"/>.
/// </summary>
public class StandaloneBuilderClockTests
{
    private readonly IFhirSchemaProvider _schemaProvider = new R4CoreSchemaProvider();

    [Fact]
    public void GivenTwoUnseededPatientBuilders_WhenBuilding_ThenIdsDiffer()
    {
        // Act
        var first = PatientBuilderFactory.Create(_schemaProvider).WithAge(40).Build();
        var second = PatientBuilderFactory.Create(_schemaProvider).WithAge(40).Build();

        // Assert
        first.Id.ShouldNotBe(second.Id);
    }

    [Fact]
    public void GivenTwoUnseededObservationBuilders_WhenBuilding_ThenIdsDiffer()
    {
        // Act
        var first = NewObservation().Build();
        var second = NewObservation().Build();

        // Assert
        first.Id.ShouldNotBe(second.Id);
    }

    [Fact]
    public void GivenDefaultClock_WhenBuildingPatient_ThenLastUpdatedIsReferenceTime()
    {
        // Act
        var patient = new PatientBuilder(_schemaProvider).Build();

        // Assert
        LastUpdated(patient).ShouldBe(FakeClock.ReferenceTime.UtcDateTime.ToString("o"));
    }

    [Fact]
    public void GivenInjectedClock_WhenBuildingPatient_ThenLastUpdatedAndAgeFollowTheClock()
    {
        // Arrange
        var instant = new DateTimeOffset(2040, 3, 10, 12, 0, 0, TimeSpan.Zero);

        // Act
        var patient = PatientBuilderFactory.Create(_schemaProvider, seed: 4)
            .WithClock(FakeClock.At(instant))
            .WithAge(30)
            .Build();

        // Assert
        LastUpdated(patient).ShouldBe(instant.UtcDateTime.ToString("o"));
        var birthDate = DateTime.Parse(patient.MutableNode()["birthDate"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);
        AgeAsOf(birthDate, instant.UtcDateTime).ShouldBe(30);
    }

    [Fact]
    public void GivenExplicitLastUpdated_WhenBuilding_ThenItOverridesTheClock()
    {
        // Arrange
        var lastUpdated = new DateTimeOffset(2022, 5, 6, 7, 8, 9, TimeSpan.FromHours(2));

        // Act
        var observation = NewObservation()
            .WithClock(FakeClock.At(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero)))
            .WithLastUpdated(lastUpdated)
            .Build();

        // Assert
        LastUpdated(observation).ShouldBe(lastUpdated.UtcDateTime.ToString("o"));
    }

    [Fact]
    public void GivenSystemClock_WhenBuildingObservation_ThenLastUpdatedIsWallClockTime()
    {
        // Arrange
        var before = DateTimeOffset.UtcNow;

        // Act
        var observation = NewObservation().WithClock(TimeProvider.System).Build();

        // Assert
        var stamped = DateTimeOffset.Parse(LastUpdated(observation), System.Globalization.CultureInfo.InvariantCulture);
        stamped.ShouldBeGreaterThanOrEqualTo(before.AddSeconds(-1));
    }

    [Fact]
    public void GivenDefaultContext_WhenCreated_ThenCurrentTimeIsOneYearBeforeReferenceTime()
    {
        // Act
        var context = new ScenarioContext();

        // Assert
        context.Seed.ShouldBe(0);
        context.Clock.ShouldBe(FakeClock.Reference);
        context.CurrentTime.ShouldBe(FakeClock.ReferenceTime.UtcDateTime.AddYears(-1));
    }

    [Fact]
    public void GivenContextIds_WhenRequestedRepeatedly_ThenTheyAreDistinctAndReproducible()
    {
        // Act
        var first = new ScenarioContext(new FakeGenerationOptions { Seed = 12 });
        var second = new ScenarioContext(new FakeGenerationOptions { Seed = 12 });
        var firstIds = new[] { first.NewId("Patient"), first.NewId("Patient"), first.NewId("Encounter") };
        var secondIds = new[] { second.NewId("Patient"), second.NewId("Patient"), second.NewId("Encounter") };

        // Assert
        firstIds.Distinct().Count().ShouldBe(3);
        firstIds.ShouldBe(secondIds);
        Guid.Parse(firstIds[0]).Version.ShouldBe(8);
    }

    private ObservationBuilder NewObservation() =>
        ObservationBuilder.Create(_schemaProvider)
            .WithCode("2339-0", "http://loinc.org", "Glucose")
            .WithSubject("example");

    private static string LastUpdated(ResourceJsonNode resource) =>
        resource.MutableNode()["meta"]!["lastUpdated"]!.GetValue<string>();

    private static int AgeAsOf(DateTime birthDate, DateTime asOf)
    {
        var age = asOf.Year - birthDate.Year;
        if (asOf < birthDate.AddYears(age))
        {
            age--;
        }

        return age;
    }
}
