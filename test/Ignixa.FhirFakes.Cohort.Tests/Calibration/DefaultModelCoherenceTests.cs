// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.Cohort.Tests.Verification;
using Ignixa.FhirFakes.Cohort.Verification;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Calibration;

/// <summary>
/// What a clinician reading a clean run of the shipped default model checks first: values that hold together within a stay
/// and within a round, and doses that agree with their order, rate and period.
/// </summary>
public class DefaultModelCoherenceTests
{
    private const ulong Seed = 42;
    private const string Diastolic = "8462-4";
    private const string Mean = "8478-0";
    private const string Systolic = "8480-6";

    // A ward dose is given at most an hour after it is due.
    private static readonly TimeSpan MaxDelay = TimeSpan.FromHours(1);

    private static readonly Dictionary<string, int> DosesPerDay = new(StringComparer.Ordinal) { ["QD"] = 1, ["BID"] = 2, ["Q8H"] = 3, ["Q6H"] = 4, ["Q4H"] = 6 };

    private static readonly Lazy<InMemoryResourceWriter> Medications = new(() => Generate(Only("medication", "icuMedication"), 150));

    private static readonly Dictionary<string, Lazy<InMemoryResourceWriter>> Vitals =
        FidelitySection.Tiers.ToDictionary(tier => tier, tier => new Lazy<InMemoryResourceWriter>(() => Generate(VitalsModel(tier), 1_500)), StringComparer.Ordinal);

    public static TheoryData<string, ResourceKind> VitalSignRuns()
    {
        TheoryData<string, ResourceKind> runs = [];
        foreach (string tier in FidelitySection.Tiers)
        {
            runs.Add(tier, ResourceKind.IcuChartObservation);
            runs.Add(tier, ResourceKind.EdVitalSignsObservation);
        }

        return runs;
    }

    [Fact]
    public void GivenTheDefaultTiers_WhenGenerated_ThenAStaysConsecutiveHemoglobinsStayClose()
    {
        // Arrange
        InMemoryResourceWriter run = Generate(Only("lab"), 100);

        // Act
        List<(double, double)> pairs =
        [
            .. EngineRuns.Parse(run, ResourceKind.LabObservation)
                .Where(o => Code(o) == "718-7" && o.ContainsKey("valueQuantity"))
                .GroupBy(o => Reference(o, "encounter"))
                .Select(stay => stay.OrderBy(o => Instant(o["effectiveDateTime"])).Select(Value).ToList())
                .SelectMany(stay => stay.Zip(stay.Skip(1))),
        ];

        // Assert
        pairs.Count.ShouldBeGreaterThan(1_000);
        SampleStatistics.Spearman(pairs).ShouldBeGreaterThan(0.8);
    }

    [Theory]
    [MemberData(nameof(VitalSignRuns))]
    public void GivenAnyTier_WhenARoundChartsBloodPressure_ThenDiastolicMeanAndSystolicAreOrderedAndCorrelated(string tier, ResourceKind kind)
    {
        // Act
        List<Dictionary<string, double>> rounds = [.. BloodPressures(tier, kind).Where(round => round.ContainsKey(Diastolic) && round.ContainsKey(Systolic))];

        // Assert
        rounds.Count.ShouldBeGreaterThan(5_000);
        rounds.ShouldAllBe(round => round[Systolic] - round[Diastolic] >= 20);
        rounds.Where(round => round.ContainsKey(Mean)).ShouldAllBe(round => round[Diastolic] < round[Mean] && round[Mean] < round[Systolic]);
        rounds.Exists(round => round.ContainsKey(Mean)).ShouldBe(kind == ResourceKind.IcuChartObservation);
        SampleStatistics.Spearman([.. rounds.Select(round => (round[Diastolic], round[Systolic]))]).ShouldBeInRange(0.75, 0.95);
    }

    [Theory]
    [MemberData(nameof(VitalSignRuns))]
    public void GivenAnyTier_WhenARoundChartsBloodPressure_ThenEachMarginalIsStillTheModels(string tier, ResourceKind kind)
    {
        // Arrange
        ItemsSection items = ModelLoader.LoadDefault().Model.Items;
        IReadOnlyDictionary<string, ItemSpec> catalog = kind == ResourceKind.IcuChartObservation ? items.Chart : items.EdVitalSigns;

        // Act / Assert
        MarginalsShouldBe(catalog, [.. BloodPressures(tier, kind)]);
    }

    [Fact]
    public void GivenAModelOfNarrowPulsePressures_WhenARoundChartsThem_ThenTheyAreOrderedAndEachMarginalIsStillTheModels()
    {
        // Arrange: pressures as low and close as a newborn's, a pulse pressure of 19 at the medians.
        EffectiveModel model = VerifierSamples.Patched(VitalsModel(FidelitySection.Correlated), """
            {
              "items": { "chart": {
                "8462-4": { "values": { "knots": [20, 26, 29, 32, 34, 36, 39, 43, 55] } },
                "8478-0": { "values": { "knots": [27, 33, 36, 39, 41, 43, 46, 50, 64] } },
                "8480-6": { "values": { "knots": [35, 44, 47, 50, 53, 56, 59, 64, 82] } }
              } }
            }
            """);

        // Act
        List<Dictionary<string, double>> rounds = [.. BloodPressures(Generate(model, 1_500), ResourceKind.IcuChartObservation)];

        // Assert
        rounds.Where(round => round.Count == 3).ShouldAllBe(round => round[Diastolic] < round[Mean] && round[Mean] < round[Systolic]);
        MarginalsShouldBe(model.Model.Items.Chart, rounds);
    }

    // Each blood pressure of the rounds is distributed as the catalog says.
    private static void MarginalsShouldBe(IReadOnlyDictionary<string, ItemSpec> catalog, List<Dictionary<string, double>> rounds)
    {
        foreach (string code in (string[])[Diastolic, Mean, Systolic])
        {
            if (!catalog.TryGetValue(code, out ItemSpec? item))
            {
                continue;
            }

            // The sample's own 101 percentiles as a table, compared as verify compares a learned one.
            double[] values = [.. rounds.Where(round => round.ContainsKey(code)).Select(round => round[code]).Order()];
            var observed = new DistributionSpec(
                DistributionFactory.QuantilesFamily, Value: null, [.. Enumerable.Range(0, 101).Select(p => values[p * (values.Length - 1) / 100])], Weights: null, Components: null);

            NumericCdf.KolmogorovSmirnov(NumericCdf.Of(item.Values), NumericCdf.Of(observed), tolerance: 0.5).ShouldBeLessThan(0.05, code);
        }
    }

    [Fact]
    public void GivenAWardOrder_WhenAdministered_ThenEachDoseFollowsTheOrdersFrequencyUntilDischarge()
    {
        // Arrange
        Dictionary<string, JsonObject> orders = ById(ResourceKind.MedicationRequest, "MedicationRequest");
        Dictionary<string, JsonObject> stays = ById(ResourceKind.HospitalEncounter, "Encounter");
        List<IGrouping<string, JsonObject>> administered = [.. EngineRuns.Parse(Medications.Value, ResourceKind.HospitalMedicationAdministration).GroupBy(a => Reference(a, "request"))];
        int multiple = 0;

        // Act / Assert
        foreach (IGrouping<string, JsonObject> doses in administered)
        {
            JsonObject order = orders[doses.Key];
            if (order["dosageInstruction"] is not { } instruction)
            {
                continue;
            }

            TimeSpan interval = TimeSpan.FromDays(1) / DosesPerDay[((string)instruction[0]!["text"]!).Split(' ')[^1]];
            DateTimeOffset authored = Instant(order["authoredOn"]);
            DateTimeOffset discharge = Instant(stays[Reference(order, "encounter")]["period"]!["end"]);
            List<DateTimeOffset> given = [.. doses.Select(dose => Instant(dose["effectiveDateTime"]))];
            multiple += given.Count > 1 ? 1 : 0;
            for (int k = 0; k < given.Count; k++)
            {
                DateTimeOffset due = authored + (k * interval);
                given[k].ShouldBeInRange(due, due + MaxDelay, $"dose {k} of {doses.Key}");
                given[k].ShouldBeLessThanOrEqualTo(discharge);
            }

            given.ShouldBe([.. given.Order()]);
        }

        multiple.ShouldBeGreaterThan(1_000);
    }

    [Fact]
    public void GivenAnIcuInfusion_WhenGenerated_ThenItsDoseIsItsRateOverItsPeriodAndOnlyTheIcuStayCutsIt()
    {
        // Arrange
        ItemsSection items = ModelLoader.LoadDefault().Model.Items;
        Dictionary<string, DosingSpec> dosing = items.Drug.Where(drug => drug.Value.Dosing != null).ToDictionary(drug => drug.Key, drug => drug.Value.Dosing!)
            .Concat(items.Compound.Values.ToDictionary(compound => compound.Code!, compound => compound.Dosing!)).ToDictionary();
        Dictionary<string, JsonObject> icuStays = ById(ResourceKind.IcuEncounter, "Encounter");
        List<JsonObject> infusions = [.. EngineRuns.Parse(Medications.Value, ResourceKind.IcuMedicationAdministration).Where(a => a.ContainsKey("effectivePeriod"))];
        int cut = 0;

        // Act / Assert
        infusions.Count.ShouldBeGreaterThan(1_000);
        foreach (JsonObject infusion in infusions)
        {
            DosingSpec spec = dosing[(string)infusion["medicationCodeableConcept"]!["coding"]![0]!["code"]!];
            JsonNode stay = icuStays[Reference(infusion, "context")]["period"]!;
            (DateTimeOffset start, DateTimeOffset end) = (Instant(infusion["effectivePeriod"]!["start"]), Instant(infusion["effectivePeriod"]!["end"]));
            double dose = infusion["dosage"]!["dose"]!["value"]!.GetValue<double>();
            string rateUnit = (string)infusion["dosage"]!["rateQuantity"]!["code"]!;
            double perHour = infusion["dosage"]!["rateQuantity"]!["value"]!.GetValue<double>() * (rateUnit == "ug/min" ? 60 / 1000.0 : 1);
            dose.ShouldBe(perHour * (end - start).TotalHours, spec.Dose * 0.002, infusion.ToJsonString());
            start.ShouldBeGreaterThanOrEqualTo(Instant(stay["start"]));
            end.ShouldBeLessThanOrEqualTo(Instant(stay["end"]));
            if (dose != spec.Dose)
            {
                cut++;
                (start, end).ShouldBe((Instant(stay["start"]), Instant(stay["end"])), "an infusion is cut only when the whole ICU stay is too short for it");
            }
        }

        cut.ShouldBeInRange(1, infusions.Count / 10);
    }

    private static List<Dictionary<string, double>> BloodPressures(string tier, ResourceKind kind) => BloodPressures(Vitals[tier].Value, kind);

    private static List<Dictionary<string, double>> BloodPressures(InMemoryResourceWriter run, ResourceKind kind) =>
    [
        .. EngineRuns.Parse(run, kind)
            .Where(o => o.ContainsKey("valueQuantity") && Code(o) is Diastolic or Mean or Systolic)
            .GroupBy(o => (Reference(o, "encounter"), ((string)o["identifier"]![0]!["value"]!).Replace(Code(o), string.Empty, StringComparison.Ordinal)))
            .Select(round => round.ToDictionary(Code, Value, StringComparer.Ordinal)),
    ];

    private static EffectiveModel VitalsModel(string tier) => VerifierSamples.Patched(
        Only("chart", "edVitalSigns"),
        "{\"volumes\":{\"chart\":{\"density\":0.03}},\"fidelity\":{\"labs\":\"" + tier + "\",\"charting\":\"" + tier + "\"}}");

    // The clean default model with only the named volume groups.
    private static EffectiveModel Only(params string[] groups)
    {
        EffectiveModel model = VerifierSamples.CleanBase(ModelLoader.LoadDefault());
        var absent = new JsonObject(model.Merged["volumes"]!.AsObject().Where(group => !groups.Contains(group.Key)).Select(group => KeyValuePair.Create(group.Key, (JsonNode?)null)));
        return VerifierSamples.Patched(model, new JsonObject { ["volumes"] = absent }.ToJsonString());
    }

    private static InMemoryResourceWriter Generate(EffectiveModel model, int patients) => EngineRuns.Generate(model, Seed, 0, patients);

    private static Dictionary<string, JsonObject> ById(ResourceKind kind, string type) =>
        EngineRuns.Parse(Medications.Value, kind).ToDictionary(resource => $"{type}/{resource["id"]}", StringComparer.Ordinal);

    private static string Code(JsonObject observation) => (string)observation["code"]!["coding"]![0]!["code"]!;

    private static double Value(JsonObject observation) => observation["valueQuantity"]!["value"]!.GetValue<double>();

    private static string Reference(JsonObject resource, string path) => (string)resource[path]!["reference"]!;

    private static DateTimeOffset Instant(JsonNode? node) => DateTimeOffset.Parse((string)node!, CultureInfo.InvariantCulture);
}
