// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Providers;

/// <summary>
/// The charting provider's five kinds: ICU chart rounds, ICU outputs and ICU datetime events within the ICU segment,
/// ED triage observations and ED vital signs within the ED visit.
/// </summary>
public class ChartingProviderTests
{
    private const ulong Seed = 42;
    private const int Patients = 200;
    private const string Loinc = "http://loinc.org";
    private const string Snomed = "http://snomed.info/sct";

    private const string ChartingPatch = """
        {"items":{"output":{"9187-6":{"values":{"family":"const","value":444,"knots":null}}},
                  "edVitalSigns":{"8867-4":{"values":{"family":"const","value":77,"knots":null}}},
                  "edTriage":{"75636-1":{"values":{"family":"const","value":2,"knots":null}}},
                  "datetimeEvent":{"233527006":{"weight":0}}},
         "volumes":{"output":{"density":2},"edVitalSigns":{"density":2},"datetimeEvent":{"density":2},"edTriage":{"density":2}}}
        """;

    private static readonly InMemoryResourceWriter Run = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, Patients);

    private static readonly Lazy<InMemoryResourceWriter> PatchedRun = new(() => EngineRuns.Generate(EngineRuns.Patched(ChartingPatch), Seed, 0, Patients));

    public static TheoryData<ResourceKind> NonChartingKinds() => [.. EngineRuns.PatientKinds.Except(EngineRuns.ChartingKinds)];

    private static readonly ResourceKind[] NewKinds =
    [
        ResourceKind.EdObservation, ResourceKind.EdVitalSignsObservation, ResourceKind.IcuOutputObservation, ResourceKind.IcuProcedureDatetimeObservation,
    ];

    public static TheoryData<ResourceKind> NewChartingKinds() => [.. NewKinds];

    [Fact]
    public void GivenEdVitalSigns_WhenGenerated_ThenVitalSignsCategoryLoincCodesAndQuantitiesWithinEdVisit()
    {
        // Arrange
        IReadOnlyDictionary<string, ItemSpec> items = EngineRuns.GoldenModel.Model.Items.EdVitalSigns;
        Dictionary<string, JsonObject> edVisits = ById(ResourceKind.EdEncounter);
        List<JsonObject> vitals = [.. EngineRuns.Parse(Run, ResourceKind.EdVitalSignsObservation)];

        // Act / Assert
        vitals.ShouldNotBeEmpty();
        vitals.Select(Code).Distinct().ShouldBe(items.Keys, ignoreOrder: true);
        foreach (JsonObject vital in vitals)
        {
            Category(vital).ShouldBe("vital-signs");
            CodeSystem(vital).ShouldBe(Loinc);
            ItemSpec item = items[Code(vital)];
            vital["code"]!["coding"]![0]!["display"]!.GetValue<string>().ShouldBe(item.Display);
            if (vital.ContainsKey("valueQuantity"))
            {
                vital["valueQuantity"]!["unit"]!.GetValue<string>().ShouldBe(item.Unit);
            }

            AssertWithin(vital, edVisits);
        }
    }

    [Fact]
    public void GivenEdVitalSigns_WhenGenerated_ThenEveryRoundChartsEveryItemAtOneInstant()
    {
        // Act
        var rounds = EngineRuns.Parse(Run, ResourceKind.EdVitalSignsObservation)
            .GroupBy(v => ((string)v["encounter"]!["reference"]!, (string)v["effectiveDateTime"]!))
            .ToList();

        // Assert
        rounds.ShouldNotBeEmpty();
        rounds.ShouldAllBe(round => round.Count() % EngineRuns.GoldenModel.Model.Items.EdVitalSigns.Count == 0);
    }

    [Fact]
    public void GivenEdTriage_WhenGenerated_ThenOneSurveyPerItemAndVisitWithinEdVisit()
    {
        // Arrange: golden edTriage counts are const 1, so every ED visit is triaged exactly once; the assessment also records
        // the chief complaint as text.
        IReadOnlyDictionary<string, ItemSpec> items = EngineRuns.GoldenModel.Model.Items.EdTriage;
        Dictionary<string, JsonObject> edVisits = ById(ResourceKind.EdEncounter);
        List<JsonObject> triage = [.. EngineRuns.Parse(Run, ResourceKind.EdObservation)];

        // Act / Assert
        triage.Count.ShouldBe(edVisits.Count * (items.Count + 1));
        foreach (JsonObject observation in triage.Where(o => o.ContainsKey("valueQuantity")))
        {
            Category(observation).ShouldBe("survey");
            CodeSystem(observation).ShouldBe(Loinc);
            items.ShouldContainKey(Code(observation));
            observation["valueQuantity"]!["unit"]!.GetValue<string>().ShouldBe("{score}");
            AssertWithin(observation, edVisits);
        }

        triage.Where(o => Code(o) == "75636-1").Select(o => o["valueQuantity"]!["value"]!.GetValue<int>()).ShouldAllBe(esi => esi >= 1 && esi <= 5);
        triage.Where(o => !o.ContainsKey("valueQuantity")).ShouldAllBe(o => Code(o) == "8661-1");
    }

    [Fact]
    public void GivenIcuOutputs_WhenGenerated_ThenValueQuantityInMillilitresWithinIcuStay()
    {
        // Arrange
        Dictionary<string, JsonObject> icuStays = ById(ResourceKind.IcuEncounter);
        List<JsonObject> outputs = [.. EngineRuns.Parse(Run, ResourceKind.IcuOutputObservation)];

        // Act / Assert
        outputs.ShouldNotBeEmpty();
        foreach (JsonObject output in outputs)
        {
            Category(output).ShouldBe("exam");
            CodeSystem(output).ShouldBe(Loinc);
            Code(output).ShouldBe("9187-6");
            output["valueQuantity"]!["unit"]!.GetValue<string>().ShouldBe("mL");
            output["valueQuantity"]!["value"]!.GetValue<decimal>().ShouldBeGreaterThanOrEqualTo(0);
            AssertWithin(output, icuStays);
        }
    }

    [Fact]
    public void GivenIcuDatetimeEvents_WhenGenerated_ThenValueDateTimeInIcuStayAndNotAfterCharting()
    {
        // Arrange
        IReadOnlyDictionary<string, CodedItemSpec> items = EngineRuns.GoldenModel.Model.Items.DatetimeEvent;
        Dictionary<string, JsonObject> icuStays = ById(ResourceKind.IcuEncounter);
        List<JsonObject> events = [.. EngineRuns.Parse(Run, ResourceKind.IcuProcedureDatetimeObservation)];

        // Act / Assert
        events.ShouldNotBeEmpty();
        events.Select(Code).Distinct().ShouldBe(items.Keys, ignoreOrder: true);
        foreach (JsonObject observation in events)
        {
            Category(observation).ShouldBe("procedure");
            CodeSystem(observation).ShouldBe(Snomed);
            observation["code"]!["coding"]![0]!["display"]!.GetValue<string>().ShouldBe(items[Code(observation)].Display);
            AssertWithin(observation, icuStays);
            JsonNode period = icuStays[(string)observation["encounter"]!["reference"]!]["period"]!;
            DateTimeOffset value = Instant(observation["valueDateTime"]);
            value.ShouldBeInRange(Instant(period["start"]), Instant(observation["effectiveDateTime"]));
        }
    }

    [Fact]
    public void GivenConstantCounts_WhenGenerated_ThenIcuKindsFollowIcuSegmentBinAndEdKindsFollowStayBin()
    {
        // Arrange: 1, 2 and 3 events for short (< 2 d), medium (< 7 d) and long segments.
        const string Counts = """{"density":1,"counts":{"short":{"family":"const","value":1,"knots":null},"medium":{"family":"const","value":2,"knots":null},"long":{"family":"const","value":3,"knots":null}}}""";
        InMemoryResourceWriter output = EngineRuns.Generate(
            EngineRuns.Patched("{\"volumes\":{\"output\":" + Counts + ",\"datetimeEvent\":" + Counts + ",\"edVitalSigns\":" + Counts + ",\"edTriage\":" + Counts + "}}"),
            Seed,
            0,
            Patients);
        ItemsSection items = EngineRuns.GoldenModel.Model.Items;
        Dictionary<string, JsonObject> hospitalStays = EngineRuns.Parse(output, ResourceKind.HospitalEncounter).ToDictionary(h => $"Encounter/{h["id"]}");
        Dictionary<ResourceKind, Dictionary<string, int>> counts = NewKinds.ToDictionary(
            kind => kind, kind => EngineRuns.Parse(output, kind).CountBy(o => (string)o["encounter"]!["reference"]!).ToDictionary());

        // Act / Assert
        foreach (JsonObject icu in EngineRuns.Parse(output, ResourceKind.IcuEncounter))
        {
            int events = Events(Days(icu));
            Count(ResourceKind.IcuOutputObservation, icu).ShouldBe(events * items.Output.Count);
            Count(ResourceKind.IcuProcedureDatetimeObservation, icu).ShouldBe(events);
        }

        foreach (JsonObject ed in EngineRuns.Parse(output, ResourceKind.EdEncounter))
        {
            JsonObject stay = hospitalStays[(string)ed["partOf"]!["reference"]!];
            int events = Events(Days(stay));
            Count(ResourceKind.EdVitalSignsObservation, ed).ShouldBe(events * items.EdVitalSigns.Count);
            Count(ResourceKind.EdObservation, ed).ShouldBe(events * (items.EdTriage.Count + 1));
        }

        static double Days(JsonObject encounter) => (Instant(encounter["period"]!["end"]) - Instant(encounter["period"]!["start"])).TotalDays;

        static int Events(double days) => days < 2 ? 1 : days < 7 ? 2 : 3;

        int Count(ResourceKind kind, JsonObject encounter) => counts[kind].GetValueOrDefault($"Encounter/{encounter["id"]}");
    }

    [Theory]
    [MemberData(nameof(NonChartingKinds))]
    public void GivenChartingModelChange_WhenGenerated_ThenOtherProviderBytesUnchanged(ResourceKind kind)
    {
        // Arrange: an empty kind would make the comparison vacuous.
        Run.Get(kind).ShouldNotBeEmpty();

        // Act / Assert
        PatchedRun.Value.ToNdjson(kind).ShouldBe(Run.ToNdjson(kind));
    }

    [Fact]
    public void GivenNewChartingGroupsChange_WhenGenerated_ThenIcuChartBytesUnchangedAndNewKindsChange()
    {
        // Act
        InMemoryResourceWriter patched = PatchedRun.Value;

        // Assert
        patched.ToNdjson(ResourceKind.IcuChartObservation).ShouldBe(Run.ToNdjson(ResourceKind.IcuChartObservation));
        foreach (ResourceKind kind in NewKinds)
        {
            patched.ToNdjson(kind).ShouldNotBe(Run.ToNdjson(kind), kind.ToString());
        }
    }

    [Fact]
    public void GivenSameDistributionForEdAndIcuHeartRate_WhenGenerated_ThenValuesAtTheSameStayAndRoundDiffer()
    {
        // Arrange: with identical distributions, shared uniforms (same provider, scope and slot) would give identical
        // values; the ED catalog's catalog-qualified named scope must make them differ.
        const string Uniform = """{"decimals":3,"values":{"family":"quantiles","knots":[0,1000]}}""";
        InMemoryResourceWriter output = EngineRuns.Generate(
            EngineRuns.Patched("{\"items\":{\"chart\":{\"8867-4\":" + Uniform + "},\"edVitalSigns\":{\"8867-4\":" + Uniform + "}}}"), Seed, 0, Patients);
        Dictionary<string, string> stayOf = EngineRuns.EncounterKinds.Skip(1).SelectMany(kind => EngineRuns.Parse(output, kind))
            .ToDictionary(e => $"Encounter/{e["id"]}", e => (string)e["partOf"]!["reference"]!);

        // Act: each kind's heart rates per stay, in round order (the emission order within an encounter); a result not
        // performed has none.
        Dictionary<string, decimal?[]> ed = HeartRates(ResourceKind.EdVitalSignsObservation);
        Dictionary<string, decimal?[]> icu = HeartRates(ResourceKind.IcuChartObservation);
        List<(decimal Ed, decimal Icu)> pairs =
        [
            .. ed.Where(stay => icu.ContainsKey(stay.Key))
                .SelectMany(stay => stay.Value.Zip(icu[stay.Key]))
                .Where(pair => pair.First.HasValue && pair.Second.HasValue)
                .Select(pair => (pair.First!.Value, pair.Second!.Value)),
        ];

        // Assert
        pairs.Count.ShouldBeGreaterThan(10);
        pairs.ShouldAllBe(pair => pair.Ed != pair.Icu);

        Dictionary<string, decimal?[]> HeartRates(ResourceKind kind) =>
            EngineRuns.Parse(output, kind).Where(o => Code(o) == "8867-4")
                .GroupBy(o => stayOf[(string)o["encounter"]!["reference"]!])
                .ToDictionary(g => g.Key, g => g.Select(o => o["valueQuantity"]?["value"]?.GetValue<decimal>()).ToArray());
    }

    [Fact]
    public void GivenIcuChartValueChange_WhenGenerated_ThenNewChartingKindsUnchanged()
    {
        // Arrange: the ED vital signs chart the same LOINC codes as the ICU chart, but from their own named scopes.
        EffectiveModel patched = EngineRuns.Patched("""{"items":{"chart":{"8867-4":{"values":{"family":"const","value":150,"knots":null}}}}}""");

        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(patched, Seed, 0, Patients);

        // Assert
        foreach (ResourceKind kind in NewKinds)
        {
            output.ToNdjson(kind).ShouldBe(Run.ToNdjson(kind), kind.ToString());
        }
    }

    [Theory]
    [MemberData(nameof(NewChartingKinds))]
    public void GivenDensityHalved_WhenGenerated_ThenRetainedEventsKeepTheirBytes(ResourceKind kind)
    {
        // Arrange
        string group = kind switch
        {
            ResourceKind.EdObservation => "edTriage",
            ResourceKind.EdVitalSignsObservation => "edVitalSigns",
            ResourceKind.IcuOutputObservation => "output",
            _ => "datetimeEvent",
        };
        // ED triage is one per visit in the golden model, so it is thinned from two per visit.
        string counts = kind == ResourceKind.EdObservation
            ? ""","counts":{"short":{"family":"const","value":2},"medium":{"family":"const","value":2},"long":{"family":"const","value":2}}"""
            : string.Empty;
        IReadOnlyList<byte[]> baseline = EngineRuns.Generate(EngineRuns.Patched("{\"volumes\":{\"" + group + "\":{\"density\":1" + counts + "}}}"), Seed, 0, Patients).Get(kind);
        EffectiveModel thinned = EngineRuns.Patched("{\"volumes\":{\"" + group + "\":{\"density\":0.5" + counts + "}}}");

        // Act
        IReadOnlyList<byte[]> retained = EngineRuns.Generate(thinned, Seed, 0, Patients).Get(kind);

        // Assert
        retained.Count.ShouldBeGreaterThan(0);
        retained.Count.ShouldBeLessThan(baseline.Count);
        HashSet<string> baseLines = [.. baseline.Select(Convert.ToBase64String)];
        retained.ShouldAllBe(line => baseLines.Contains(Convert.ToBase64String(line)));
    }

    [Fact]
    public void GivenNewGroupsAbsent_WhenGenerated_ThenNewKindsEmptyAndIcuChartUnchanged()
    {
        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(
            EngineRuns.Patched("""{"volumes":{"output":null,"datetimeEvent":null,"edTriage":null,"edVitalSigns":null}}"""), Seed, 0, Patients);

        // Assert
        NewKinds.ShouldAllBe(kind => output.Get(kind).Count == 0);
        output.ToNdjson(ResourceKind.IcuChartObservation).ShouldBe(Run.ToNdjson(ResourceKind.IcuChartObservation));
    }

    [Fact]
    public void GivenChartItemsAbsent_WhenGenerated_ThenOtherChartingKindsStillEmitted()
    {
        // Act: baselines of codes only the chart catalog has would be orphaned, which validation rejects.
        InMemoryResourceWriter output = EngineRuns.Generate(
            EngineRuns.Patched("""{"items":{"chart":null},"baselines":{"8310-5":null,"8462-4":null,"9279-1":null}}"""), Seed, 0, Patients);

        // Assert
        output.Get(ResourceKind.IcuChartObservation).ShouldBeEmpty();
        NewKinds.ShouldAllBe(kind => output.ToNdjson(kind) == Run.ToNdjson(kind));
    }

    [Fact]
    public void GivenRoundedKinds_WhenGenerated_ThenEachRoundIsIssuedOnceWithinTheValidationWindowAfterItsEffectiveTime()
    {
        foreach (ResourceKind kind in new[] { ResourceKind.IcuChartObservation, ResourceKind.IcuOutputObservation, ResourceKind.EdObservation, ResourceKind.EdVitalSignsObservation })
        {
            // Act
            List<IGrouping<(string, string), JsonObject>> rounds =
            [
                .. EngineRuns.Parse(Run, kind).GroupBy(o => ((string)o["encounter"]!["reference"]!, (string)o["effectiveDateTime"]!)),
            ];

            // Assert
            rounds.ShouldNotBeEmpty(kind.ToString());
            foreach (IGrouping<(string, string), JsonObject> round in rounds)
            {
                round.Select(o => (string)o["issued"]!).Distinct().Count().ShouldBe(1, kind.ToString());
                AssertIssuedWithinWindow(round.First(), ChartingProvider.ValidationLagMinSeconds, ChartingProvider.ValidationLagMaxSeconds);
            }
        }
    }

    [Fact]
    public void GivenIcuDatetimeEvents_WhenGenerated_ThenEachIsIssuedWithinTheValidationWindowAfterItsCharting()
    {
        // Act
        List<JsonObject> events = [.. EngineRuns.Parse(Run, ResourceKind.IcuProcedureDatetimeObservation)];

        // Assert
        events.ShouldNotBeEmpty();
        events.ShouldAllBe(e => e.ContainsKey("issued"));
        foreach (JsonObject observation in events)
        {
            AssertIssuedWithinWindow(observation, ChartingProvider.ValidationLagMinSeconds, ChartingProvider.ValidationLagMaxSeconds);
        }
    }

    [Fact]
    public void GivenIcuChart_WhenGenerated_ThenAShareOfRoundsCarriesEveryRangedItemsModelReferenceRange()
    {
        // Arrange
        IReadOnlyDictionary<string, ItemSpec> items = EngineRuns.GoldenModel.Model.Items.Chart;
        List<IGrouping<(string, string), JsonObject>> rounds =
        [
            .. EngineRuns.Parse(Run, ResourceKind.IcuChartObservation)
                .Where(o => o.ContainsKey("valueQuantity"))
                .GroupBy(o => ((string)o["encounter"]!["reference"]!, (string)o["effectiveDateTime"]!)),
        ];

        // Act
        int ranged = 0;
        foreach (IGrouping<(string, string), JsonObject> round in rounds)
        {
            bool[] carries = [.. round.Select(o => o.ContainsKey("referenceRange"))];
            carries.Distinct().Count().ShouldBe(1, "a round charts every item's range or none");
            if (!carries[0])
            {
                continue;
            }

            ranged++;
            foreach (JsonObject observation in round)
            {
                ItemSpec item = items[Code(observation)];
                JsonNode range = observation["referenceRange"]![0]!;
                range["low"]!["value"]!.GetValue<double>().ShouldBe(item.ReferenceLow!.Value);
                range["high"]!["value"]!.GetValue<double>().ShouldBe(item.ReferenceHigh!.Value);
                range["low"]!["unit"]!.GetValue<string>().ShouldBe(item.Unit);
            }
        }

        // Assert
        AssertShare(ranged, rounds.Count, ChartingProvider.ReferenceRangeShare);
    }

    [Fact]
    public void GivenIcuChart_WhenGenerated_ThenAShareOfRoundsChartsTheHeartRhythmAsTextAtTheRoundsInstant()
    {
        // Arrange
        List<JsonObject> chart = [.. EngineRuns.Parse(Run, ResourceKind.IcuChartObservation)];
        HashSet<(string, string)> rounds = [.. chart.Where(o => o.ContainsKey("valueQuantity")).Select(RoundOf)];

        // Act
        List<JsonObject> rhythms = [.. chart.Where(o => o.ContainsKey("valueString"))];

        // Assert
        rhythms.ShouldNotBeEmpty();
        rhythms.ShouldAllBe(o => Code(o) == "8884-9" && CodeSystem(o) == Loinc && (string)o["code"]!["coding"]![0]!["display"]! == "Heart rate rhythm");
        rhythms.ShouldAllBe(o => Category(o) == "exam" && (string)o["category"]![0]!["coding"]![0]!["display"]! == "Exam");
        chart.Where(o => o.ContainsKey("valueQuantity")).ShouldAllBe(o => Category(o) == "vital-signs");
        rhythms.Select(o => (string)o["valueString"]!).Distinct().ShouldBeSubsetOf(ChartingProvider.HeartRhythms);
        rhythms.ShouldAllBe(o => rounds.Contains(RoundOf(o)));
        rhythms.Select(RoundOf).Distinct().Count().ShouldBe(rhythms.Count);
        AssertShare(rhythms.Count, rounds.Count, ChartingProvider.HeartRhythmShare);
    }

    [Fact]
    public void GivenEdTriage_WhenGenerated_ThenEveryAssessmentRecordsOneChiefComplaintAsText()
    {
        // Arrange
        List<JsonObject> triage = [.. EngineRuns.Parse(Run, ResourceKind.EdObservation)];

        // Act
        List<JsonObject> complaints = [.. triage.Where(o => o.ContainsKey("valueString"))];

        // Assert
        complaints.Count.ShouldBe(triage.Select(RoundOf).Distinct().Count());
        complaints.Select(RoundOf).Distinct().Count().ShouldBe(complaints.Count);
        complaints.ShouldAllBe(o => Code(o) == "8661-1" && (string)o["code"]!["coding"]![0]!["display"]! == "Chief complaint - Reported");
        complaints.Select(o => (string)o["valueString"]!).Distinct().ShouldBeSubsetOf(ChartingProvider.ChiefComplaints);
        complaints.Select(o => (string)o["valueString"]!).Distinct().Count().ShouldBeGreaterThan(3);
    }

    [Fact]
    public void GivenEdVitalSigns_WhenGenerated_ThenAShareOfResultsIsNotPerformedWithAReasonInPlaceOfTheValue()
    {
        // Arrange
        List<JsonObject> vitals = [.. EngineRuns.Parse(Run, ResourceKind.EdVitalSignsObservation)];

        // Act
        List<JsonObject> absent = [.. vitals.Where(o => o.ContainsKey("dataAbsentReason"))];

        // Assert
        absent.ShouldAllBe(o => !o.ContainsKey("valueQuantity") && !o.ContainsKey("valueString"));
        foreach (JsonObject observation in absent)
        {
            JsonNode coding = observation["dataAbsentReason"]!["coding"]![0]!;
            ((string)coding["system"]!).ShouldBe("http://terminology.hl7.org/CodeSystem/data-absent-reason");
            ((string)coding["code"]!).ShouldBe("not-performed");
            ((string)coding["display"]!).ShouldBe("Not Performed");
            ((string)observation["status"]!).ShouldBe("cancelled");
        }

        vitals.Except(absent).ShouldAllBe(o => (string)o["status"]! == "final");
        AssertShare(absent.Count, vitals.Count, ChartingProvider.EdVitalSignsNotPerformedShare);
        EngineRuns.Parse(Run, ResourceKind.IcuChartObservation).ShouldAllBe(o => !o.ContainsKey("dataAbsentReason"));
    }

    private static (string Encounter, string Effective) RoundOf(JsonObject observation) =>
        ((string)observation["encounter"]!["reference"]!, (string)observation["effectiveDateTime"]!);

    // Within four binomial standard errors (and at least one record) of the expected share.
    private static void AssertShare(int hits, int trials, double share)
    {
        trials.ShouldBeGreaterThan(100);
        double tolerance = Math.Max(4 * Math.Sqrt(share * (1 - share) / trials), 1.0 / trials);
        ((double)hits / trials).ShouldBeInRange(share - tolerance, share + tolerance, $"{hits} of {trials}");
    }

    private static void AssertIssuedWithinWindow(JsonObject observation, long minSeconds, long maxSeconds)
    {
        double lag = (Instant(observation["issued"]) - Instant(observation["effectiveDateTime"])).TotalSeconds;
        lag.ShouldBeInRange(minSeconds, maxSeconds, (string)observation["id"]!);
    }

    private static Dictionary<string, JsonObject> ById(ResourceKind kind) =>
        EngineRuns.Parse(Run, kind).ToDictionary(e => $"Encounter/{e["id"]}");

    private static void AssertWithin(JsonObject observation, Dictionary<string, JsonObject> encounters)
    {
        string encounter = (string)observation["encounter"]!["reference"]!;
        encounters.ShouldContainKey(encounter);
        JsonObject parent = encounters[encounter];
        parent["subject"]!["reference"]!.GetValue<string>().ShouldBe((string)observation["subject"]!["reference"]!);
        JsonNode period = parent["period"]!;
        Instant(observation["effectiveDateTime"]).ShouldBeInRange(Instant(period["start"]), Instant(period["end"]));
    }

    private static string Category(JsonObject observation) => (string)observation["category"]![0]!["coding"]![0]!["code"]!;

    private static string Code(JsonObject observation) => (string)observation["code"]!["coding"]![0]!["code"]!;

    private static string CodeSystem(JsonObject observation) => (string)observation["code"]!["coding"]![0]!["system"]!;

    private static DateTimeOffset Instant(JsonNode? node) => DateTimeOffset.Parse((string)node!, CultureInfo.InvariantCulture);
}
