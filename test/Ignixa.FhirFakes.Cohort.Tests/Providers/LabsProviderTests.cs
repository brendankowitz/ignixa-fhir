// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Providers;

/// <summary>The labs provider's release shapes: when a draw's results are issued, and the draws rejected unperformed.</summary>
public class LabsProviderTests
{
    private const ulong Seed = 42;
    private const int Patients = 200;

    private static readonly InMemoryResourceWriter Run = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, Patients);

    [Fact]
    public void GivenLabDraws_WhenGenerated_ThenEveryResultOfADrawIsIssuedOnceWithinTheTurnaroundAfterCollection()
    {
        // Act
        List<IGrouping<string, JsonObject>> draws = [.. Results().GroupBy(Specimen)];

        // Assert
        draws.ShouldNotBeEmpty();
        foreach (IGrouping<string, JsonObject> draw in draws)
        {
            draw.Select(o => (string)o["issued"]!).Distinct().Count().ShouldBe(1);
            double lag = (Instant(draw.First()["issued"]) - Instant(draw.First()["effectiveDateTime"])).TotalSeconds;
            lag.ShouldBeInRange(LabsProvider.TurnaroundMinSeconds, LabsProvider.TurnaroundMaxSeconds);
        }
    }

    [Fact]
    public void GivenLabDraws_WhenGenerated_ThenAShareOfDrawsIsRejectedAndEveryResultOfItNotPerformedWithTheRejectionNote()
    {
        // Arrange
        List<IGrouping<string, JsonObject>> draws = [.. Results().GroupBy(Specimen)];

        // Act
        List<IGrouping<string, JsonObject>> rejected = [.. draws.Where(draw => draw.Any(o => o.ContainsKey("dataAbsentReason")))];

        // Assert
        foreach (JsonObject result in rejected.SelectMany(draw => draw))
        {
            result.ContainsKey("valueQuantity").ShouldBeFalse();
            result.ContainsKey("valueString").ShouldBeFalse();
            result.ContainsKey("interpretation").ShouldBeFalse();
            JsonNode coding = result["dataAbsentReason"]!["coding"]![0]!;
            ((string)coding["system"]!).ShouldBe("http://terminology.hl7.org/CodeSystem/data-absent-reason");
            ((string)coding["code"]!).ShouldBe("not-performed");
            ((string)result["note"]![0]!["text"]!).ShouldBe(LabsProvider.RejectedSpecimenNote);
        }

        Results().Where(o => !o.ContainsKey("dataAbsentReason")).ShouldAllBe(o => !o.ContainsKey("note"));
        double tolerance = Math.Max(4 * Math.Sqrt(LabsProvider.RejectedSpecimenShare * (1 - LabsProvider.RejectedSpecimenShare) / draws.Count), 1.0 / draws.Count);
        ((double)rejected.Count / draws.Count).ShouldBeInRange(LabsProvider.RejectedSpecimenShare - tolerance, LabsProvider.RejectedSpecimenShare + tolerance);
        rejected.ShouldNotBeEmpty();
    }

    private static List<JsonObject> Results() => [.. EngineRuns.Parse(Run, ResourceKind.LabObservation)];

    private static string Specimen(JsonObject observation) => (string)observation["specimen"]!["reference"]!;

    private static DateTimeOffset Instant(JsonNode? node) => DateTimeOffset.Parse((string)node!, CultureInfo.InvariantCulture);
}
