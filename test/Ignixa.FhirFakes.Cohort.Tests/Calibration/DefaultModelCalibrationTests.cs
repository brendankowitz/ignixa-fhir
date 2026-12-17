// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Calibration;

/// <summary>
/// Pins the shipped default model to the rounded headline aggregates of the reference corpus (seed 42, 500 patients,
/// full density, reference resources counted once per facility of the run), and checks that its output is R4-valid and
/// referentially complete and that the model file conforms to its published schema and names its sources.
/// </summary>
public class DefaultModelCalibrationTests
{
    private const ulong Seed = 42;
    private const int Patients = 500;
    private const int CensusPatients = 100;
    private const int SamplesPerKind = 3;

    private const double ResourcesPerPatient = 9_300;
    private const double BytesPerPatient = 8_300_000;
    private const double ChartShare = 0.72;
    private const double LabShare = 0.12;

    private const string ModelResource = "Ignixa.FhirFakes.Cohort.Resources.default-model.json";
    private const string SchemaResource = "Ignixa.FhirFakes.Cohort.Resources.cohort-model.schema.json";
    private const string SourcesResource = "Ignixa.FhirFakes.Cohort.Resources.default-model.sources.md";

    // Rows of the sources document's volume tables: "| short | 0.1, 0.4, ... |", "| `volumes.lab` | hospital | 3 | 12 | ... |" and
    // "| `volumes.diagnosis` | 1, 3, ... | ... | ... | ... |" (a cell may also be "same" or "const 1").
    private static readonly Regex DayRow = new(@"^\| (short|medium|long) \| ([0-9., ]+) \|$", RegexOptions.CultureInvariant);
    private static readonly Regex RateRow = new(@"^\| `volumes\.(\w+)` \| (?:ICU|hospital) \| ([0-9.]+) \| ([0-9.]+) \|", RegexOptions.CultureInvariant);
    private static readonly Regex CountRow = new(
        @"^\| `volumes\.(\w+)` \| ((?:[0-9]+(?:, [0-9]+)*)|const [0-9]+) \| ((?:[0-9]+(?:, [0-9]+)*)|same|const [0-9]+) \| ((?:[0-9]+(?:, [0-9]+)*)|same|const [0-9]+) \| [^|]+ \|$",
        RegexOptions.CultureInvariant);

    // The measured catalogs whose items carry reference intervals.
    private static readonly string[] GridCatalogs = ["lab", "chart", "edVitalSigns"];

    private static readonly Lazy<EffectiveModel> Model = new(ModelLoader.LoadDefault);

    private static readonly Lazy<Totals> Calibration = new(() =>
        Totals.Of(CalibrationRun.Measure(CohortEngine.Create(Model.Value, new EngineOptions(Seed)), Patients)));

    // Facilities 0 to 2 give every reference kind (one Organization per facility) three samples; the census patients all
    // belong to facility 0, as they would in a run.
    private static readonly Lazy<CensusWriter> Census = new(() =>
    {
        CohortEngine engine = CohortEngine.Create(Model.Value, new EngineOptions(Seed));
        var writer = new CensusWriter(SamplesPerKind);
        for (long facility = 0; facility < SamplesPerKind; facility++)
        {
            engine.GenerateReference(facility, writer);
        }

        for (long i = 0; i < CensusPatients; i++)
        {
            engine.GeneratePatient(i, writer);
        }

        return writer;
    });

    public static TheoryData<ResourceKind> AllKinds() => [.. ResourceKinds.All.Select(kind => kind.Kind)];

    [Fact]
    public void GivenDefaultModel_WhenCalibrated_ThenResourcesPerPatientWithinFivePercentOfHeadline() =>
        Calibration.Value.ResourcesPerPatient.ShouldBeInRange(ResourcesPerPatient * 0.95, ResourcesPerPatient * 1.05, Calibration.Value.Breakdown);

    [Fact]
    public void GivenDefaultModel_WhenCalibrated_ThenBytesPerPatientWithinTenPercentOfHeadline() =>
        Calibration.Value.BytesPerPatient.ShouldBeInRange(BytesPerPatient * 0.9, BytesPerPatient * 1.1, Calibration.Value.Breakdown);

    [Fact]
    public void GivenDefaultModel_WhenCalibrated_ThenChartShareOfResourcesIsHeadline() =>
        Calibration.Value.Share(ResourceKind.IcuChartObservation).ShouldBeInRange(ChartShare - 0.02, ChartShare + 0.02, Calibration.Value.Breakdown);

    [Fact]
    public void GivenDefaultModel_WhenCalibrated_ThenLabShareOfResourcesIsHeadline() =>
        Calibration.Value.Share(ResourceKind.LabObservation).ShouldBeInRange(LabShare - 0.02, LabShare + 0.02, Calibration.Value.Breakdown);

    [Fact]
    public void GivenDefaultModel_WhenCalibrated_ThenTopPercentOfPatientsStaysBelowThePlanHeavyTailWarning() =>
        Calibration.Value.TopPercentByteShare.ShouldBeLessThan(PlanCalculator.HeavyTailShareThreshold, Calibration.Value.Breakdown);

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void GivenDefaultModelRun_WhenSamplesOfKindValidated_ThenR4Clean(ResourceKind kind)
    {
        // Act
        IReadOnlyList<byte[]> samples = Census.Value.Samples(kind);
        List<string> errors = [.. samples.SelectMany(sample => R4Validator.Errors(sample))];

        // Assert
        samples.Count.ShouldBe(SamplesPerKind, $"{kind}: {Census.Value.Count(kind)} resources in {CensusPatients} patients");
        errors.ShouldBeEmpty();
    }

    [Fact]
    public void GivenDefaultModelRun_WhenReferencesCensused_ThenEveryReferenceResolves()
    {
        // Act
        IReadOnlyList<string> dangling = Census.Value.Dangling();

        // Assert
        Census.Value.DistinctReferences.ShouldBeGreaterThan(CensusPatients);
        dangling.ShouldBeEmpty();
    }

    [Fact]
    public void GivenDefaultModelFile_WhenValidatedAgainstSchema_ThenConforms() =>
        SchemaSubsetValidator.Validate(Resource(SchemaResource), Resource(ModelResource)).ShouldBeEmpty();

    [Theory]
    [InlineData("""{"topology": null}""", "$: missing required property 'topology'")]
    [InlineData("""{"population": {"deceasedShare": "0.1"}}""", "$.population.deceasedShare: expected number, found String")]
    [InlineData("""{"population": {"deceasedShare": 1.5}}""", "$.population.deceasedShare: 1.5 violates maximum 1")]
    [InlineData("""{"unknownSection": {}}""", "$: property 'unknownSection' is not allowed")]
    [InlineData("""{"topology": {"losDays": {"family": "normal", "knots": [1, 2]}}}""", "$.topology.losDays: matches 0 oneOf alternatives")]
    [InlineData("""{"chains": {"requestToNowhere": {"share": 0.5, "children": {"family": "const", "value": 1}}}}""", "$.chains.requestToNowhere (name): \"requestToNowhere\" is not one of")]
    [InlineData("""{"items": {"lab": {"718-7": {"decimals": 1.5}}}}""", "$.items.lab.718-7.decimals: expected integer, found Number")]
    public void GivenBrokenModel_WhenValidatedAgainstSchema_ThenViolationReported(string patch, string expected)
    {
        // Arrange
        JsonObject broken = JsonMergePatch.Apply(Resource(ModelResource), JsonNode.Parse(patch)!.AsObject());

        // Act
        IReadOnlyList<string> errors = SchemaSubsetValidator.Validate(Resource(SchemaResource), broken);

        // Assert
        errors.ShouldContain(error => error.StartsWith(expected, StringComparison.Ordinal), string.Join("\n", errors));
    }

    [Fact]
    public void GivenSourcesDocument_WhenRead_ThenNamesEverySectionGroupCatalogAndChainOfTheDefaultModel()
    {
        // Arrange
        string sources = ResourceText(SourcesResource);
        JsonObject model = Resource(ModelResource);

        // Act
        List<string> paths =
        [
            .. model.Select(section => section.Key),
            .. model["volumes"]!.AsObject().Select(group => $"volumes.{group.Key}"),
            .. model["chains"]!.AsObject().Select(chain => $"chains.{chain.Key}"),
            .. model["items"]!.AsObject().Select(catalog => $"items.{catalog.Key}"),
            .. model["support"]!["verification"]!.AsObject().Select(kind => $"support.verification.{kind.Key}"),
        ];

        // Assert
        paths.Where(path => !sources.Contains($"`{path}`", StringComparison.Ordinal)).ShouldBeEmpty();
    }

    [Fact]
    public void GivenSourcesVolumeRecipes_WhenRecomputed_ThenEveryVolumeGroupsKnotsMatchTheModel()
    {
        // Arrange: the day table, the rate-based groups (base + rate × day, two significant figures) and the count tables.
        string[] lines = ResourceText(SourcesResource).Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        Dictionary<string, decimal[]> days = lines
            .Select(line => DayRow.Match(line))
            .Where(match => match.Success)
            .ToDictionary(match => match.Groups[1].Value, match => Numbers(match.Groups[2].Value), StringComparer.Ordinal);
        Dictionary<string, Dictionary<string, decimal[]>> expected = new(StringComparer.Ordinal);
        foreach (Match rate in lines.Select(line => RateRow.Match(line)).Where(match => match.Success))
        {
            decimal start = decimal.Parse(rate.Groups[2].Value, CultureInfo.InvariantCulture);
            decimal perDay = decimal.Parse(rate.Groups[3].Value, CultureInfo.InvariantCulture);
            expected.Add(rate.Groups[1].Value, days.ToDictionary(bin => bin.Key, bin => bin.Value.Select(day => TwoSignificantFigures(start + (perDay * day))).ToArray()));
        }

        foreach (Match table in lines.Select(line => CountRow.Match(line)).Where(match => match.Success))
        {
            decimal[] shortKnots = Knots(table.Groups[2].Value, null);
            expected.Add(table.Groups[1].Value, new(StringComparer.Ordinal)
            {
                ["short"] = shortKnots,
                ["medium"] = Knots(table.Groups[3].Value, shortKnots),
                ["long"] = Knots(table.Groups[4].Value, shortKnots),
            });
        }

        JsonObject volumes = Resource(ModelResource)["volumes"]!.AsObject();

        // Act
        Dictionary<string, Dictionary<string, decimal[]>> actual = volumes
            .Where(group => group.Value is JsonObject)
            .ToDictionary(
                group => group.Key,
                group => group.Value!["counts"]!.AsObject().ToDictionary(
                    bin => bin.Key,
                    bin => bin.Value!["family"]!.GetValue<string>() == "const"
                        ? [bin.Value["value"]!.GetValue<decimal>()]
                        : bin.Value["knots"]!.AsArray().Select(knot => knot!.GetValue<decimal>()).ToArray(),
                    StringComparer.Ordinal),
                StringComparer.Ordinal);

        // Assert
        days.Keys.ShouldBe(["short", "medium", "long"], ignoreOrder: true);
        expected.Keys.ShouldBe(actual.Keys, ignoreOrder: true);
        foreach ((string group, Dictionary<string, decimal[]> bins) in actual)
        {
            foreach ((string bin, decimal[] knots) in bins)
            {
                knots.ShouldBe(expected[group][bin], $"volumes.{group}.counts.{bin}");
            }
        }
    }

    [Fact]
    public void GivenMeasuredItemsWithReferenceIntervals_WhenKnotsRead_ThenEachLiesOnItsDocumentedGrid()
    {
        // Arrange: the grid step is the 1-2-5 value at or below a tenth of the item's reference interval.
        JsonObject items = Resource(ModelResource)["items"]!.AsObject();

        // Act
        List<string> offGrid =
        [
            .. GridCatalogs
                .SelectMany(catalog => items[catalog]!.AsObject().Select(item => (Path: $"items.{catalog}.{item.Key}", Item: item.Value!.AsObject())))
                .Where(entry => entry.Item.ContainsKey("referenceLow"))
                .SelectMany(entry =>
                {
                    decimal step = GridStep((entry.Item["referenceHigh"]!.GetValue<decimal>() - entry.Item["referenceLow"]!.GetValue<decimal>()) / 10);
                    return entry.Item["values"]!["knots"]!.AsArray()
                        .Select(knot => knot!.GetValue<decimal>())
                        .Where(knot => knot % step != 0)
                        .Select(knot => string.Create(CultureInfo.InvariantCulture, $"{entry.Path}: {knot} is off the {step} grid"));
                }),
        ];

        // Assert
        offGrid.ShouldBeEmpty();
    }

    // Two significant figures, halves away from zero (the sources' "half up" for these positive counts).
    private static decimal TwoSignificantFigures(decimal value)
    {
        if (value == 0)
        {
            return 0;
        }

        decimal scale = 1;
        while (Math.Abs(value) / scale >= 100)
        {
            scale *= 10;
        }

        while (Math.Abs(value) / scale < 10)
        {
            scale /= 10;
        }

        return Math.Round(value / scale, MidpointRounding.AwayFromZero) * scale;
    }

    private static decimal GridStep(decimal tenth)
    {
        decimal power = 1;
        while (power > tenth)
        {
            power /= 10;
        }

        while (power * 10 <= tenth)
        {
            power *= 10;
        }

        decimal mantissa = tenth / power;
        return power * (mantissa >= 5 ? 5 : mantissa >= 2 ? 2 : 1);
    }

    private static decimal[] Numbers(string list) =>
        [.. list.Split(',', StringSplitOptions.TrimEntries).Select(number => decimal.Parse(number, CultureInfo.InvariantCulture))];

    // A count-table cell: a knot list, "same" (as the short bin) or "const N".
    private static decimal[] Knots(string cell, decimal[]? shortKnots) => cell switch
    {
        "same" => shortKnots ?? throw new FormatException("The short bin cannot be \"same\"."),
        _ when cell.StartsWith("const ", StringComparison.Ordinal) => [decimal.Parse(cell["const ".Length..], CultureInfo.InvariantCulture)],
        _ => Numbers(cell),
    };

    private static JsonObject Resource(string name) => JsonNode.Parse(ResourceText(name))!.AsObject();

    private static string ResourceText(string name)
    {
        using Stream stream = typeof(CohortInfo).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded resource {name} is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>A run's totals by kind: the patients' output plus each facility's reference output once.</summary>
    private sealed record Totals(IReadOnlyDictionary<string, KindTotals> ByKind, long Resources, long Bytes, double TopPercentByteShare)
    {
        public double ResourcesPerPatient => (double)Resources / Patients;

        public double BytesPerPatient => (double)Bytes / Patients;

        // Every kind's per-patient volume and share, largest first, so a calibration failure shows what to retune.
        public string Breakdown
        {
            get
            {
                var text = new StringBuilder();
                text.Append(CultureInfo.InvariantCulture, $"per patient: {ResourcesPerPatient:F0} resources, {BytesPerPatient:F0} bytes; top 1% of patients hold {TopPercentByteShare:P1} of patient bytes\n");
                foreach ((string kind, KindTotals totals) in ByKind.OrderByDescending(entry => entry.Value.Bytes).ThenBy(entry => entry.Key, StringComparer.Ordinal))
                {
                    double bytesPerResource = totals.Resources == 0 ? 0 : (double)totals.Bytes / totals.Resources;
                    text.Append(
                        CultureInfo.InvariantCulture,
                        $"{kind,-40} {totals.Resources / (double)Patients,9:F1} res {(double)totals.Resources / Resources,7:P1} {totals.Bytes / (double)Patients,11:F0} B {(double)totals.Bytes / Bytes,7:P1} {bytesPerResource,6:F0} B/res\n");
                }

                return text.ToString();
            }
        }

        public static Totals Of(CalibrationResult result)
        {
            long facilities = result.FacilityCount(result.Patients);
            Dictionary<string, KindTotals> byKind = result.ByKind.ToDictionary(
                entry => entry.Key,
                entry => result.FacilityByKind.TryGetValue(entry.Key, out KindTotals? facility)
                    ? new KindTotals(entry.Value.Resources + (facility.Resources * facilities), entry.Value.Bytes + (facility.Bytes * facilities))
                    : entry.Value,
                StringComparer.Ordinal);
            return new Totals(byKind, byKind.Values.Sum(t => t.Resources), byKind.Values.Sum(t => t.Bytes), result.TopPercentByteShare);
        }

        public double Share(ResourceKind kind) => (double)ByKind[ResourceKinds.Get(kind).Name].Resources / Resources;
    }
}
