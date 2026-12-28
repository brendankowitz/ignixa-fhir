// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.DataQuality;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Messiness;

/// <summary>
/// Leaf faults are applied field by field as resources are emitted: each rated fault shows in its field, keeps the
/// resource R4-valid, is recorded once per resource it changes, and never shifts a provider draw, so every resource the
/// ledger does not name keeps its clean bytes.
/// </summary>
public class LeafFaultTests
{
    private const ulong Seed = 42;
    private const int Patients = 40;

    // Two-sided 99% normal quantile.
    private const double Z99 = 2.5758;

    private static readonly FaultKind[] LeafFaults = FaultModels.LeafFaults;

    private static readonly ResourceKind[] MeasuredKinds =
    [
        ResourceKind.LabObservation,
        ResourceKind.EdObservation,
        ResourceKind.EdVitalSignsObservation,
        ResourceKind.IcuChartObservation,
        ResourceKind.IcuOutputObservation,
    ];

    private static readonly Lazy<FaultRun> Clean = new(() => FaultRun.Generate(EngineRuns.GoldenModel, Seed, Patients));

    // The leaves of a coding, in ordinal order.
    private static readonly string[] CodingLeaves = ["code", "display", "system"];

    public static TheoryData<FaultKind> LeafFaultData => [.. LeafFaults];

    [Fact]
    public void GivenObservedMissingUnitRates_When2000PatientsGenerated_ThenWithinBinomialBounds()
    {
        // Arrange
        EffectiveModel model = FaultModels.WithFaults(
            scale: 1,
            (FaultKind.MissingUnit, ResourceKind.LabObservation, 0.058),
            (FaultKind.MissingUnit, ResourceKind.IcuChartObservation, 0.14));

        // Act
        FaultRun run = FaultRun.Generate(model, Seed, 2_000);

        // Assert
        foreach ((ResourceKind kind, double rate) in new[] { (ResourceKind.LabObservation, 0.058), (ResourceKind.IcuChartObservation, 0.14) })
        {
            // Results with a quantity to label: a text result or one not performed without a range has none.
            List<byte[]> resources = [.. run.Writer.Get(kind).Where(HasQuantity)];
            int unitless = resources.Count(resource => resource.AsSpan().IndexOf("\"unit\":"u8) < 0);
            double bound = Z99 * Math.Sqrt(rate * (1 - rate) / resources.Count);

            resources.Count.ShouldBeGreaterThan(5_000, kind.ToString());
            Math.Abs(((double)unitless / resources.Count) - rate).ShouldBeLessThan(bound, kind.ToString());
            run.Records.Count(record => record.Kind == kind).ShouldBe(unitless, kind.ToString());
        }

        run.Records.ShouldAllBe(record => record.Fault == FaultKind.MissingUnit);
    }

    [Fact]
    public void GivenScaleZero_WhenGenerated_ThenBytesEqualCleanBase()
    {
        // Arrange
        EffectiveModel model = FaultModels.WithFaults(scale: 0, rate: 1, LeafFaults);

        // Act
        FaultRun run = FaultRun.Generate(model, Seed, Patients);

        // Assert
        run.Records.ShouldBeEmpty();
        foreach (ResourceKindInfo kind in ResourceKinds.All)
        {
            run.Writer.ToNdjson(kind.Kind).ShouldBe(Clean.Value.Writer.ToNdjson(kind.Kind), kind.Name);
        }
    }

    [Fact]
    public void GivenLeafFaults_WhenGenerated_ThenExactlyTheRecordedResourcesChange()
    {
        // Arrange
        EffectiveModel model = FaultModels.WithFaults(scale: 1, rate: 0.3, LeafFaults);

        // Act
        FaultRun run = FaultRun.Generate(model, Seed, Patients);

        // Assert: faults never add, drop or reorder resources, and never shift another resource's draws.
        HashSet<(ResourceKind, string)> recorded = [.. run.Records.Select(record => (record.Kind, record.ResourceId))];
        recorded.Count.ShouldBeGreaterThan(1_000);
        foreach (ResourceKindInfo kind in ResourceKinds.All)
        {
            IReadOnlyList<byte[]> clean = Clean.Value.Writer.Get(kind.Kind);
            IReadOnlyList<byte[]> faulted = run.Writer.Get(kind.Kind);
            faulted.Count.ShouldBe(clean.Count, kind.Name);
            for (int i = 0; i < clean.Count; i++)
            {
                string id = FaultRun.Id(clean[i]);
                FaultRun.Id(faulted[i]).ShouldBe(id, kind.Name);
                faulted[i].AsSpan().SequenceEqual(clean[i]).ShouldBe(!recorded.Contains((kind.Kind, id)), $"{kind.Name}/{id}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(LeafFaultData))]
    public void GivenOneLeafFaultAtRateOne_WhenGenerated_ThenEveryRecordShowsInItsField(FaultKind fault)
    {
        // Arrange
        EffectiveModel model = FaultModels.WithFaults(scale: 1, rate: 1, fault);
        Dictionary<(ResourceKind, string), byte[]> clean = Clean.Value.ById();

        // Act
        FaultRun run = FaultRun.Generate(model, Seed, Patients);

        // Assert
        Dictionary<(ResourceKind, string), byte[]> faulted = run.ById();
        run.Records.ShouldAllBe(record => record.Fault == fault);
        run.Records.Select(record => (record.Kind, record.ResourceId)).ShouldBeUnique();
        foreach (ResourceKind kind in FaultCatalogue.Get(fault).AppliesTo)
        {
            if (Clean.Value.Writer.Get(kind).Count > 0)
            {
                run.Records.ShouldContain(record => record.Kind == kind, $"{fault} on {kind}");
            }
        }

        foreach (FaultRecord record in run.Records)
        {
            LeafDiff diff = LeafDiff.Of(clean[(record.Kind, record.ResourceId)], faulted[(record.Kind, record.ResourceId)]);
            ShowsFault(fault, diff).ShouldBeTrue($"{fault} on {record.Kind}/{record.ResourceId}: {diff}");
        }
    }

    [Fact]
    public void GivenLeafFaults_WhenAtLeast500FaultedResourcesValidated_ThenR4Valid()
    {
        // Arrange
        EffectiveModel model = FaultModels.WithFaults(scale: 1, rate: 0.5, LeafFaults);
        FaultRun run = FaultRun.Generate(model, Seed, Patients);
        Dictionary<(ResourceKind, string), byte[]> faulted = run.ById();

        // Up to 80 resources per fault, in record order, so every fault is represented.
        HashSet<(ResourceKind, string)> sample = [];
        foreach (IGrouping<FaultKind, FaultRecord> group in run.Records.GroupBy(record => record.Fault))
        {
            sample.UnionWith(group.Select(record => (record.Kind, record.ResourceId)).Distinct().Take(80));
        }

        // Act
        List<string> errors = [.. sample.SelectMany(key => R4Validator.Errors(faulted[key]))];

        // Assert
        run.Records.Select(record => record.Fault).Distinct().ShouldBe(LeafFaults, ignoreOrder: true);
        sample.Count.ShouldBeGreaterThanOrEqualTo(500);
        errors.ShouldBeEmpty();
    }

    [Fact]
    public void GivenCompetingFaultsAtRateOne_WhenGenerated_ThenOnlyTheFirstInPrecedenceApplies()
    {
        // Arrange: value faults rank sentinel, implausible, float noise; unit faults missing before variant; coded
        // elements free text before fallback; a statement's display placeholder before trailing whitespace.
        EffectiveModel model = FaultModels.WithFaults(
            scale: 1,
            rate: 1,
            FaultKind.SentinelValue,
            FaultKind.ImplausibleValue,
            FaultKind.FloatNoise,
            FaultKind.MissingUnit,
            FaultKind.UnitVariant,
            FaultKind.FreeTextCode,
            FaultKind.CodeSystemFallback);
        EffectiveModel statements = FaultModels.WithFaults(
            scale: 1,
            (FaultKind.PlaceholderText, ResourceKind.EdMedicationStatement, 1),
            (FaultKind.TrailingWhitespace, ResourceKind.EdMedicationStatement, 1));
        EffectiveModel labs = FaultModels.WithFaults(
            scale: 1,
            (FaultKind.PlaceholderText, ResourceKind.LabObservation, 1),
            (FaultKind.SentinelValue, ResourceKind.LabObservation, 1),
            (FaultKind.FloatNoise, ResourceKind.LabObservation, 1));

        // Act
        FaultRun run = FaultRun.Generate(model, Seed, Patients);
        FaultRun statementRun = FaultRun.Generate(statements, Seed, Patients);
        FaultRun labRun = FaultRun.Generate(labs, Seed, Patients);

        // Assert: lab codes cannot be free text, so they alone fall back to the local system.
        run.Records.Select(record => record.Fault).Distinct()
            .ShouldBe([FaultKind.SentinelValue, FaultKind.MissingUnit, FaultKind.FreeTextCode, FaultKind.CodeSystemFallback], ignoreOrder: true);
        run.Records.Where(record => record.Fault == FaultKind.CodeSystemFallback).ShouldAllBe(record => record.Kind == ResourceKind.LabObservation);
        foreach (ResourceKind kind in MeasuredKinds)
        {
            IReadOnlyList<byte[]> clean = Clean.Value.Writer.Get(kind);
            run.Records.Count(record => record.Kind == kind && record.Fault == FaultKind.SentinelValue)
                .ShouldBe(clean.Count(resource => resource.AsSpan().IndexOf("\"valueQuantity\""u8) >= 0), kind.ToString());
            run.Records.Count(record => record.Kind == kind && record.Fault == FaultKind.MissingUnit).ShouldBe(clean.Count(HasQuantity), kind.ToString());
        }

        statementRun.Records.ShouldNotBeEmpty();
        statementRun.Records.ShouldAllBe(record => record.Fault == FaultKind.PlaceholderText);
        labRun.Records.Count.ShouldBe(Clean.Value.Writer.Get(ResourceKind.LabObservation).Count);
        labRun.Records.ShouldAllBe(record => record.Fault == FaultKind.PlaceholderText);
    }

    [Fact]
    public void GivenFloatNoiseInExponentForm_WhenValidated_ThenR4Valid()
    {
        // Arrange: a magnitude below 1e-4 makes the shortest round-trip text use an exponent.
        var emitter = new ChartObservationEmitter(new ChartShape(
            "http://example.org/fhir/StructureDefinition/chart-observation", "http://example.org/fhir/sid/chart", "http://loinc.org", "vital-signs"));
        var values = new ChartObservationValues(
            "0193a000-0000-8000-8000-000000000001", "chart-1", "8867-4", "Heart rate", "patient-1", "encounter-1", 1_700_000_000,
            DecimalLiteral.WithFloatNoise(new ScaledDecimal(1, 5)), "/min", "/min");
        var output = new ArrayBufferWriter<byte>();

        // Act
        emitter.Write(in values, output);

        // Assert
        string json = Encoding.UTF8.GetString(output.WrittenSpan);
        json.ShouldContain("\"value\":1.0000000000000003E-05,", Case.Sensitive);
        R4Validator.Errors(output.WrittenSpan.ToArray()).ShouldBeEmpty();
    }

    [Fact]
    public void GivenLedger_WhenGenerated_ThenBytesEqualRunWithoutLedger()
    {
        // Arrange
        EffectiveModel model = FaultModels.WithFaults(scale: 1, rate: 0.3, LeafFaults);

        // Act
        FaultRun withLedger = FaultRun.Generate(model, Seed, Patients);
        InMemoryResourceWriter withoutLedger = EngineRuns.Generate(model, Seed, 0, Patients);

        // Assert
        withLedger.Records.ShouldNotBeEmpty();
        EngineRuns.Render(withLedger.Writer).ShouldBe(EngineRuns.Render(withoutLedger));
    }

    [Fact]
    public void GivenCodeSystemFallbackRatedWithoutLocalCodeSystem_WhenLoaded_ThenErrorAtCanonical()
    {
        // Act
        ModelValidationException error = Should.Throw<ModelValidationException>(() => EngineRuns.Patched(
            """{"messiness":{"faults":{"CodeSystemFallback":{"HospitalCondition":0.1}}}}"""));

        // Assert
        error.Errors.Select(e => e.JsonPath).ShouldBe(["$.canonicals.localCodeSystem"]);
    }

    [Fact]
    public void GivenCodeSystemFallbackAtScaleZeroWithoutLocalCodeSystem_WhenLoaded_ThenValid() =>
        EngineRuns.Patched("""{"messiness":{"scale":0,"faults":{"CodeSystemFallback":{"HospitalCondition":0.1}}}}""")
            .Model.Messiness.Scale.ShouldBe(0);

    private static bool HasQuantity(byte[] resource) =>
        resource.AsSpan().IndexOf("\"valueQuantity\""u8) >= 0 || resource.AsSpan().IndexOf("\"referenceRange\""u8) >= 0;

    private static bool ShowsFault(FaultKind fault, LeafDiff diff) => fault switch
    {
        FaultKind.UnitVariant => diff.Removed.Count == 0 && diff.Added.Count == 0 && diff.Changed.Count > 0
            && diff.Changed.All(path => path.EndsWith(".unit", StringComparison.Ordinal))
            && diff.Changed.Select(path => diff.After[path]).Distinct().Count() == 1,
        FaultKind.MissingUnit => diff.Added.Count == 0 && diff.Changed.Count == 0 && diff.Removed.Any(path => path.EndsWith(".unit", StringComparison.Ordinal))
            && diff.Removed.All(path => QuantityPath(path) && (path.EndsWith(".unit", StringComparison.Ordinal) || path.EndsWith(".system", StringComparison.Ordinal) || path.EndsWith(".code", StringComparison.Ordinal))),
        FaultKind.SentinelValue => ValueOnly(diff) && diff.After["valueQuantity.value"] == "999999",
        FaultKind.ImplausibleValue => ValueOnly(diff)
            && Math.Abs(Number(diff.After["valueQuantity.value"])) > Math.Abs(Number(diff.Before["valueQuantity.value"])),
        FaultKind.FloatNoise => diff.Removed.Count == 0 && diff.Added.Count == 0 && diff.Changed.SequenceEqual(["valueQuantity.value"])
            && Number(diff.After["valueQuantity.value"]) == Math.BitIncrement(Number(diff.Before["valueQuantity.value"]))
            && diff.After["valueQuantity.value"] == Number(diff.After["valueQuantity.value"]).ToString("R", CultureInfo.InvariantCulture),
        FaultKind.ReducedDatePrecision => diff.Removed.Count == 0 && diff.Added.Count == 0 && diff.Changed.Count > 0
            && diff.Changed.All(path => diff.Before[path].Length == 27 && diff.After[path] == diff.Before[path][..11] + "\""),
        FaultKind.TrailingWhitespace => diff.Removed.Count == 0 && diff.Added.Count == 0 && DisplayWithItsText(diff)
            && diff.After[diff.Changed[0]] == diff.Before[diff.Changed[0]][..^1] + " \"",
        // A placeholder replaces the result: its value and interpretation, or the reason and note of one not performed.
        FaultKind.PlaceholderText => (diff.Removed.Count == 0 && diff.Added.Count == 0 && DisplayWithItsText(diff) && diff.After[diff.Changed[0]] == "\"___\"")
            || (diff.Changed.Count == 0 && diff.Added.SequenceEqual(["valueString"]) && diff.After["valueString"] == "\"___\""
                && (diff.Removed.Contains("valueQuantity.value") || diff.Removed.Contains("dataAbsentReason.coding[0].code"))
                && diff.Removed.All(path => path.StartsWith("valueQuantity.", StringComparison.Ordinal) || path.StartsWith("interpretation[", StringComparison.Ordinal)
                    || path.StartsWith("dataAbsentReason.", StringComparison.Ordinal) || path.StartsWith("note[", StringComparison.Ordinal))),
        FaultKind.FreeTextCode => diff.Changed.Count == 0 && diff.Removed.Count > 0 && diff.Removed[0].Contains(".coding[0].", StringComparison.Ordinal)
            && FreeText(diff, diff.Removed[0][..diff.Removed[0].IndexOf(".coding[0].", StringComparison.Ordinal)]),
        FaultKind.CodeSystemFallback => diff.Removed.Count == 0 && diff.Added.Count == 0 && diff.Changed.Count == 1
            && diff.Changed[0].EndsWith(".coding[0].system", StringComparison.Ordinal) && !diff.Changed[0].StartsWith("category", StringComparison.Ordinal)
            && diff.After[diff.Changed[0]] == $"\"{FaultModels.LocalSystem}\"",
        _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, "Not a leaf fault."),
    };

    // A coding's display alone changed or, where the concept carries the display again as its text, the two alike.
    private static bool DisplayWithItsText(LeafDiff diff) =>
        diff.Changed.Count > 0 && diff.Changed[0].EndsWith(".coding[0].display", StringComparison.Ordinal)
        && (diff.Changed.Count == 1
            || (diff.Changed.Count == 2
                && diff.Changed[1] == $"{diff.Changed[0][..^".coding[0].display".Length]}.text"
                && diff.After[diff.Changed[1]] == diff.After[diff.Changed[0]]));

    // The concept lost its coding and kept the display as its text: added where the concept had none, else unchanged.
    private static bool FreeText(LeafDiff diff, string concept) =>
        diff.Removed.Order(StringComparer.Ordinal).SequenceEqual([.. CodingLeaves.Select(leaf => $"{concept}.coding[0].{leaf}")])
        && (diff.Added.SequenceEqual([$"{concept}.text"])
            ? diff.After[$"{concept}.text"] == diff.Before[$"{concept}.coding[0].display"]
            : diff.Added.Count == 0 && diff.Before[$"{concept}.text"] == diff.Before[$"{concept}.coding[0].display"]);

    // Only the value changed, and with it at most the lab interpretation flag that is read from it.
    private static bool ValueOnly(LeafDiff diff) =>
        diff.Removed.Count == 0 && diff.Added.Count == 0 && diff.Changed.Contains("valueQuantity.value")
        && diff.Changed.All(path => path is "valueQuantity.value" or "interpretation[0].coding[0].code");

    // A leaf of the value quantity or of a reference bound.
    private static bool QuantityPath(string path) =>
        path.StartsWith("valueQuantity.", StringComparison.Ordinal) || path.StartsWith("referenceRange[", StringComparison.Ordinal);

    private static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

}
