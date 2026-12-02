// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

/// <summary>
/// The flavor's systematic quirks: a hospital stay's last location ends after the stay (ED and ICU locations end with their
/// encounter), almost every ED visit ends before the hospital stay it leads to starts, and hospital procedure times are padded to local midnight. They are on by
/// default, switchable as a group or one by one, never faults and never scaled by <c>messiness.scale</c>.
/// </summary>
public class QuirkTests
{
    private const ulong Seed = 42;
    private const int Patients = 40;

    // Every stay arrives through the ED so the ED share is measured over enough visits for a stable 98% floor.
    private const int EdPatients = 600;
    private const string AllEd = """{"topology":{"edShare":1}}""";

    private const string QuirksOff = """{"quirks":{"enabled":false}}""";

    // The encounters the quirks reshape, the padded hospital procedures, and every kind timed within the ED visit, which now
    // ends earlier. ICU encounters keep their bytes: their location ends with them.
    private static readonly ResourceKind[] QuirkKinds =
    [
        ResourceKind.HospitalEncounter,
        ResourceKind.EdEncounter,
        ResourceKind.HospitalProcedure,
        ResourceKind.EdProcedure,
        ResourceKind.EdMedicationDispense,
        ResourceKind.EdMedicationStatement,
        ResourceKind.EdObservation,
        ResourceKind.EdVitalSignsObservation,
    ];

    private static readonly InMemoryResourceWriter Quirky = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, Patients);

    private static readonly Lazy<InMemoryResourceWriter> EdRun = new(() => EngineRuns.Generate(EngineRuns.Patched(AllEd), Seed, 0, EdPatients));

    [Fact]
    public void GivenDefaultQuirks_WhenGenerated_ThenEveryHospitalStaysLastLocationEndsAfterTheStay()
    {
        // Act
        List<JsonObject> stays = [.. EngineRuns.Parse(Quirky, ResourceKind.HospitalEncounter)];

        // Assert
        stays.ShouldNotBeEmpty();
        stays.ShouldAllBe(stay => LastLocationEnd(stay) > End(stay));
    }

    [Theory]
    [InlineData(ResourceKind.EdEncounter)]
    [InlineData(ResourceKind.IcuEncounter)]
    public void GivenDefaultQuirks_WhenGenerated_ThenEdAndIcuLocationsEndWithTheirEncounter(ResourceKind kind)
    {
        // Act
        List<JsonObject> encounters = [.. EngineRuns.Parse(Quirky, kind)];

        // Assert
        encounters.ShouldNotBeEmpty();
        encounters.ShouldAllBe(encounter => LastLocationEnd(encounter) == End(encounter));
    }

    [Fact]
    public void GivenDefaultQuirks_WhenGenerated_ThenOverrunHasAMedianOfMinutesAndATailUpTo4Hours()
    {
        // Act
        List<double> hours = [.. EngineRuns.Parse(EdRun.Value, ResourceKind.HospitalEncounter)
            .Select(stay => (LastLocationEnd(stay) - End(stay)).TotalHours)
            .Order()];

        // Assert: authored knots put the median at 0.2 h (12 minutes) and the maximum at 4 h.
        hours.Count.ShouldBeGreaterThan(1_000);
        hours[hours.Count / 2].ShouldBeInRange(0.15, 0.25);
        hours[^1].ShouldBeLessThanOrEqualTo(4);
        hours[^1].ShouldBeGreaterThan(1);
    }

    [Fact]
    public void GivenDefaultQuirks_WhenGenerated_ThenAbout99PercentButNotAllEdVisitsEndBeforeAdmission()
    {
        // Act
        (int before, int total) = EdEndsBeforeAdmission(EdRun.Value);

        // Assert: the share is 0.99; the floor leaves room for sampling over the run's visits.
        total.ShouldBeGreaterThan(1_000);
        ((double)before / total).ShouldBeGreaterThanOrEqualTo(0.98);
        before.ShouldBeLessThan(total);
    }

    [Fact]
    public void GivenDefaultQuirks_WhenGenerated_ThenEveryEdVisitKeepsAPositiveLength() =>
        EngineRuns.Parse(EdRun.Value, ResourceKind.EdEncounter).ShouldAllBe(visit => Start(visit) < End(visit));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void GivenSecondsLongEdVisits_WhenGenerated_ThenTheyKeepAPositiveLengthAndEndByAdmission(int seconds)
    {
        // Arrange
        string hours = (seconds / 3600.0).ToString("R", CultureInfo.InvariantCulture);
        EffectiveModel model = EngineRuns.Patched(
            "{\"topology\":{\"edShare\":1},\"timeline\":{\"edToAdmissionHours\":{\"family\":\"const\",\"value\":" + hours + ",\"knots\":null}}}");

        // Act
        InMemoryResourceWriter writer = EngineRuns.Generate(model, Seed, 0, Patients);
        Dictionary<string, DateTimeOffset> admissions = EngineRuns.Parse(writer, ResourceKind.HospitalEncounter)
            .ToDictionary(stay => $"Encounter/{stay["id"]}", Start, StringComparer.Ordinal);
        List<JsonObject> visits = [.. EngineRuns.Parse(writer, ResourceKind.EdEncounter)];

        // Assert
        visits.ShouldNotBeEmpty();
        visits.ShouldAllBe(visit => (End(visit) - Start(visit)).TotalSeconds >= 1);
        visits.ShouldAllBe(visit => End(visit) <= admissions[(string)visit["partOf"]!["reference"]!]);
    }

    [Fact]
    public void GivenDefaultQuirks_WhenGenerated_ThenHospitalProcedureTimesAreLocalMidnight()
    {
        // Act
        List<string> times = PerformedDateTimes(Quirky, ResourceKind.HospitalProcedure);

        // Assert
        times.ShouldNotBeEmpty();
        times.ShouldAllBe(time => IsLocalMidnight(time));
    }

    [Fact]
    public void GivenDefaultQuirks_WhenGenerated_ThenEdAndIcuProcedureTimesAreNotPadded()
    {
        // Act
        List<string> edTimes = PerformedDateTimes(Quirky, ResourceKind.EdProcedure);
        List<string> icuStarts = [.. EngineRuns.Parse(Quirky, ResourceKind.IcuProcedure).Select(p => (string)p["performedPeriod"]!["start"]!)];

        // Assert
        edTimes.ShouldContain(time => !IsLocalMidnight(time));
        icuStarts.ShouldContain(time => !IsLocalMidnight(time));
    }

    [Fact]
    public void GivenQuirksDisabledAsAGroup_WhenGenerated_ThenNoQuirkOccurs()
    {
        // Act
        InMemoryResourceWriter clean = EngineRuns.Generate(EngineRuns.Patched(QuirksOff), Seed, 0, Patients);

        // Assert
        AssertNoLocationOverrun(clean);
        AssertNoEdLead(clean);
        AssertNoMidnightPadding(clean);
    }

    [Fact]
    public void GivenGroupDisabledButEachQuirkOn_WhenGenerated_ThenNoQuirkOccurs()
    {
        // Arrange
        EffectiveModel model = EngineRuns.Patched(
            """{"quirks":{"enabled":false,"lastLocationOverrun":true,"edEndsBeforeAdmission":true,"midnightProcedureTimes":true}}""");

        // Act / Assert
        EngineRuns.Render(EngineRuns.Generate(model, Seed, 0, Patients))
            .ShouldBe(EngineRuns.Render(EngineRuns.Generate(EngineRuns.Patched(QuirksOff), Seed, 0, Patients)));
    }

    [Fact]
    public void GivenOnlyLastLocationOverrunOff_WhenGenerated_ThenOnlyThatQuirkIsAbsent()
    {
        // Act
        InMemoryResourceWriter writer = EngineRuns.Generate(EngineRuns.Patched("""{"quirks":{"lastLocationOverrun":false}}"""), Seed, 0, Patients);

        // Assert
        AssertNoLocationOverrun(writer);
        EdEndsBeforeAdmission(writer).Before.ShouldBeGreaterThan(0);
        PerformedDateTimes(writer, ResourceKind.HospitalProcedure).ShouldAllBe(time => IsLocalMidnight(time));
    }

    [Fact]
    public void GivenOnlyEdEndsBeforeAdmissionOff_WhenGenerated_ThenOnlyThatQuirkIsAbsent()
    {
        // Act
        InMemoryResourceWriter writer = EngineRuns.Generate(EngineRuns.Patched("""{"quirks":{"edEndsBeforeAdmission":false}}"""), Seed, 0, Patients);

        // Assert
        AssertNoEdLead(writer);
        EngineRuns.Parse(writer, ResourceKind.HospitalEncounter).ShouldAllBe(encounter => LastLocationEnd(encounter) > End(encounter));
        PerformedDateTimes(writer, ResourceKind.HospitalProcedure).ShouldAllBe(time => IsLocalMidnight(time));
    }

    [Fact]
    public void GivenOnlyMidnightProcedureTimesOff_WhenGenerated_ThenOnlyThatQuirkIsAbsent()
    {
        // Act
        InMemoryResourceWriter writer = EngineRuns.Generate(EngineRuns.Patched("""{"quirks":{"midnightProcedureTimes":false}}"""), Seed, 0, Patients);

        // Assert
        AssertNoMidnightPadding(writer);
        EngineRuns.Parse(writer, ResourceKind.HospitalEncounter).ShouldAllBe(encounter => LastLocationEnd(encounter) > End(encounter));
        EdEndsBeforeAdmission(writer).Before.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenMessinessScaleZero_WhenGenerated_ThenQuirksStillOccur()
    {
        // Arrange: every fault rated, but scale 0 injects none of them.
        EffectiveModel model = EngineRuns.FaultPatched("""{"messiness":{"scale":0}}""");

        // Act
        InMemoryResourceWriter writer = EngineRuns.Generate(model, Seed, 0, Patients);

        // Assert
        EngineRuns.Parse(writer, ResourceKind.HospitalEncounter).ShouldAllBe(encounter => LastLocationEnd(encounter) > End(encounter));
        EdEndsBeforeAdmission(writer).Before.ShouldBeGreaterThan(0);
        PerformedDateTimes(writer, ResourceKind.HospitalProcedure).ShouldAllBe(time => IsLocalMidnight(time));
    }

    [Fact]
    public void GivenQuirksToggled_WhenGenerated_ThenOnlyEncounterAndEncounterTimedBytesChange()
    {
        // Act
        InMemoryResourceWriter clean = EngineRuns.Generate(EngineRuns.Patched(QuirksOff), Seed, 0, Patients);

        // Assert: quirks reshape times only; they add no resource and shift no provider's draws.
        foreach (ResourceKind kind in EngineRuns.PatientKinds)
        {
            Quirky.Get(kind).Count.ShouldBe(clean.Get(kind).Count, kind.ToString());
            if (QuirkKinds.Contains(kind))
            {
                Quirky.ToNdjson(kind).ShouldNotBe(clean.ToNdjson(kind), kind.ToString());
            }
            else
            {
                Quirky.ToNdjson(kind).ShouldBe(clean.ToNdjson(kind), kind.ToString());
            }
        }
    }

    private static void AssertNoLocationOverrun(InMemoryResourceWriter writer)
    {
        foreach (ResourceKind kind in EngineRuns.EncounterKinds)
        {
            EngineRuns.Parse(writer, kind).ShouldAllBe(encounter => LastLocationEnd(encounter) == End(encounter));
        }
    }

    private static void AssertNoEdLead(InMemoryResourceWriter writer)
    {
        (int before, int total) = EdEndsBeforeAdmission(writer);
        total.ShouldBeGreaterThan(0);
        before.ShouldBe(0);
    }

    private static void AssertNoMidnightPadding(InMemoryResourceWriter writer)
    {
        List<string> times = PerformedDateTimes(writer, ResourceKind.HospitalProcedure);
        times.ShouldNotBeEmpty();
        times.ShouldAllBe(time => !IsLocalMidnight(time));
    }

    // ED visits whose period ends before the start of the hospital stay they are partOf, of all ED visits.
    private static (int Before, int Total) EdEndsBeforeAdmission(InMemoryResourceWriter writer)
    {
        Dictionary<string, DateTimeOffset> admissions = EngineRuns.Parse(writer, ResourceKind.HospitalEncounter)
            .ToDictionary(encounter => (string)encounter["id"]!, Start, StringComparer.Ordinal);
        List<JsonObject> edVisits = [.. EngineRuns.Parse(writer, ResourceKind.EdEncounter)];
        int before = edVisits.Count(visit => End(visit) < admissions[((string)visit["partOf"]!["reference"]!)["Encounter/".Length..]]);
        return (before, edVisits.Count);
    }

    private static List<string> PerformedDateTimes(InMemoryResourceWriter writer, ResourceKind kind) =>
        [.. EngineRuns.Parse(writer, kind).Select(procedure => (string)procedure["performedDateTime"]!)];

    private static bool IsLocalMidnight(string dateTime) => dateTime.AsSpan(10, 9).SequenceEqual("T00:00:00");

    private static DateTimeOffset Start(JsonObject encounter) => Instant(encounter["period"]!["start"]!);

    private static DateTimeOffset End(JsonObject encounter) => Instant(encounter["period"]!["end"]!);

    private static DateTimeOffset LastLocationEnd(JsonObject encounter) => Instant(encounter["location"]!.AsArray()[^1]!["period"]!["end"]!);

    private static DateTimeOffset Instant(JsonNode value) => DateTimeOffset.Parse((string)value!, CultureInfo.InvariantCulture);
}
