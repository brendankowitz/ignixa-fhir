// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.DataQuality;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// Round-trips the items section: generate a corpus from a known model (edited after generation where a test needs a
/// variant the engine never writes), learn it back and compare the learned catalogs with the generating ones.
/// </summary>
public class ItemAnalyzerTests
{
    private const ulong Seed = 42;
    private const int Patients = 1000;
    private const int GridSize = 4001;

    // Two-sided 99% normal quantile.
    private const double Z99 = 2.5758;

    private static readonly (string Name, ResourceKind Kind)[] MeasuredCatalogs =
    [
        ("lab", ResourceKind.LabObservation),
        ("chart", ResourceKind.IcuChartObservation),
        ("output", ResourceKind.IcuOutputObservation),
        ("edTriage", ResourceKind.EdObservation),
        ("edVitalSigns", ResourceKind.EdVitalSignsObservation),
    ];

    private static readonly Lazy<Corpus> Golden = new(() => Corpus.Of(EngineRuns.GoldenModel, Patients));

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenEveryMeasuredItemKeepsItsDisplayUnitDecimalsRangeAndValues()
    {
        // Arrange
        Corpus corpus = Golden.Value;

        // Act / Assert
        foreach ((string name, ResourceKind kind) in MeasuredCatalogs)
        {
            IReadOnlyDictionary<string, ItemSpec> generating = Catalog(corpus.Model.Model.Items, name);
            IReadOnlyDictionary<string, ItemSpec> learned = Catalog(corpus.Merged.Items, name);
            corpus.Learned["items"]![name]!.AsObject().Select(entry => entry.Key).ShouldBe(generating.Keys.Order(StringComparer.Ordinal));
            foreach ((string code, ItemSpec spec) in generating)
            {
                string label = $"{name}.{code}";
                ItemSpec item = learned[code];
                item.Display.ShouldBe(spec.Display, label);
                item.Unit.ShouldBe(spec.Unit, label);
                item.Decimals.ShouldBe(spec.Decimals, label);
                item.Values.Family.ShouldBe("quantiles", label);
                item.Values.Knots!.Count.ShouldBeGreaterThanOrEqualTo(10, label);

                // Lab results and a share of ICU chart rounds carry their range; every other kind is written without one, so
                // it is learned as none.
                (double? low, double? high) = kind is ResourceKind.LabObservation or ResourceKind.IcuChartObservation ? (spec.ReferenceLow, spec.ReferenceHigh) : (null, null);
                item.ReferenceLow.ShouldBe(low, label);
                item.ReferenceHigh.ShouldBe(high, label);

                double[] observed = [.. Values(corpus.Writer, kind, code)];
                double[] sampled = [.. Grid(item)];
                SampleStatistics.KolmogorovSmirnov(observed, sampled).ShouldBeLessThan(0.03, label);
            }
        }
    }

    [Fact]
    public void GivenTwoPercentSentinelSpike_WhenLearned_ThenItIsASentinelFaultAndNotAValue()
    {
        // Arrange: the generating model draws 999999, the catalogued sentinel, as 2% of glucose values.
        Corpus corpus = Corpus.Of(EngineRuns.Patched(SpikePatch("2345-7", 0.02, 999999)), Patients);

        // Act
        DistributionSpec values = corpus.Merged.Items.Lab["2345-7"].Values;

        // Assert: faults are rates, never distribution components.
        values.Family.ShouldBe("quantiles");
        values.Knots![^1].ShouldBeLessThan(1000);
        // The fault's trials are the results with a value: a result not performed has none.
        int valued = corpus.Writer.Get(ResourceKind.LabObservation).Count(result => result.AsSpan().IndexOf("\"valueQuantity\""u8) >= 0);
        double share = (double)Values(corpus.Writer, ResourceKind.LabObservation, "2345-7").Count(value => value == 999999) / valued;
        ((double)corpus.Learned["messiness"]!["faults"]!["SentinelValue"]!["LabObservation"]!).ShouldBe(share, 0.000001);
        corpus.Merged.Items.Lab["2951-2"].Values.Family.ShouldBe("quantiles");
    }

    [Fact]
    public void GivenAFarSpikeBesideTheSentinel_WhenLearned_ThenItIsAnImplausibleFaultAndNeitherIsAValue()
    {
        // Arrange: 999998 is no catalogued sentinel, but lies far more than five times beyond every glucose value.
        Corpus corpus = Corpus.Of(EngineRuns.Patched(SpikePatch("2345-7", (0.015, 999998), (0.015, 999999))), Patients);

        // Act
        DistributionSpec values = corpus.Merged.Items.Lab["2345-7"].Values;

        // Assert
        values.Family.ShouldBe("quantiles");
        values.Knots![^1].ShouldBeLessThan(1000);
        JsonNode faults = corpus.Learned["messiness"]!["faults"]!;
        ((double)faults["SentinelValue"]!["LabObservation"]!).ShouldBeGreaterThan(0);
        ((double)faults["ImplausibleValue"]!["LabObservation"]!).ShouldBeGreaterThan(0);
        corpus.Learned["support"]!["messiness"]!["unclassified"]!.AsObject().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(5, false, 3)]
    [InlineData(12, true, 2)]
    public void GivenImplausibleOnlyPatients_WhenLearned_ThenOnlyAWellSupportedRestMakesThemImplausible(int bodyPatients, bool implausible, int knots)
    {
        // Arrange: at threshold 10, 15 patients hold only one far reading each and the others 100 real values each, so the
        // item rests on 20 or 27 patients but its other values on 5 or 12. Resting on 5, the rest is too thin to judge
        // the far readings by: they stay values. Resting on 12, they are implausible and the table holds the rest.
        JsonObject template = EngineRuns.Parse(Golden.Value.Writer, ResourceKind.LabObservation).First(observation => Code(observation) == "2345-7");
        List<CorpusRecord> records = [];
        for (int p = 0; p < bodyPatients; p++)
        {
            for (int v = 0; v < 100; v++)
            {
                records.Add(Glucose(template, records.Count, $"body-{p}", 80 + v));
            }
        }

        for (int p = 0; p < 15; p++)
        {
            records.Add(Glucose(template, records.Count, $"spike-{p}", 9999));
        }

        // Act
        JsonObject learned = Learn(EngineRuns.GoldenModel, records, new LearnOptions(MinPatientsPerCell: 10));

        // Assert
        JsonNode values = learned["items"]!["lab"]!["2345-7"]!["values"]!;
        ((long)learned["support"]!["items"]!["suppressedCells"]!).ShouldBe(0);
        ((string)values["family"]!).ShouldBe("quantiles");
        values["knots"]!.AsArray().Count.ShouldBe(knots);
        values["knots"]!.AsArray().All(knot => (double)knot! < 200).ShouldBe(implausible);
        ((double)learned["messiness"]!["faults"]!["ImplausibleValue"]!["LabObservation"]!).ShouldBe(implausible ? SectionCells.Round(15.0 / ((100 * bodyPatients) + 15), 6) : 0);
    }

    [Fact]
    public void GivenValuesWrittenWithMoreDecimalsThanTheirImplausibleReadingFits_WhenLearned_ThenDecimalsAreClampedSoTheFaultCanBeRated()
    {
        // Arrange: 300 patients with one glucose result each, 100.0 to 129.9 written with 16 decimals. The values fit 16
        // decimals (about 1.3 * 10^18 units), but ten times their reach (1299) does not (about 1.3 * 10^19 > 2^63), so a
        // learned 16 would be rejected once ImplausibleValue is rated on lab results.
        JsonObject template = EngineRuns.Parse(Golden.Value.Writer, ResourceKind.LabObservation).First(observation => Code(observation) == "2345-7");
        List<CorpusRecord> records =
            [.. Enumerable.Range(0, 300).Select(i => Glucose(template, i, $"p-{i}", JsonNode.Parse((100 + (i / 10.0)).ToString("0.0000000000000000", System.Globalization.CultureInfo.InvariantCulture))!))];

        // Act
        JsonObject learned = Learn(EngineRuns.GoldenModel, records, new LearnOptions());

        // Assert
        ((int)learned["items"]!["lab"]!["2345-7"]!["decimals"]!).ShouldBe(15);
        Should.NotThrow(() => ModelLoader.Load(
        [
            new ModelLayer("generating", EngineRuns.GoldenModel.Merged),
            new ModelLayer("learned", learned),
            new ModelLayer("rated", JsonNode.Parse("""{"messiness":{"scale":1,"faults":{"ImplausibleValue":{"LabObservation":0.001}}}}""")!.AsObject()),
        ]));
    }

    [Theory]
    [InlineData(0.0, 5.0)]
    [InlineData(0.0, 10.0)]
    public void GivenATwoValuedItem_WhenLearned_ThenNeitherValueIsImplausible(double low, double high)
    {
        // Arrange: 300 patients, each with ten glucose results, nine of them `low` and one `high`.
        JsonObject template = EngineRuns.Parse(Golden.Value.Writer, ResourceKind.LabObservation).First(observation => Code(observation) == "2345-7");
        List<CorpusRecord> records = [];
        for (int p = 0; p < 300; p++)
        {
            for (int v = 0; v < 10; v++)
            {
                records.Add(Glucose(template, records.Count, $"p-{p}", v == 0 ? high : low));
            }
        }

        // Act
        JsonObject learned = Learn(EngineRuns.GoldenModel, records, new LearnOptions());

        // Assert
        ((double)learned["messiness"]!["faults"]!["ImplausibleValue"]!["LabObservation"]!).ShouldBe(0);
        ((double)learned["items"]!["lab"]!["2345-7"]!["values"]!["knots"]!.AsArray()[^1]!).ShouldBe(high);
    }

    [Fact]
    public void GivenAHeavyTailedItemOfTwoHundredValues_WhenLearned_ThenItsTailIsNotImplausible()
    {
        // Arrange: a lognormal item (sigma 2, median 10) of one value for each of 200 patients, drawn so that its largest
        // value lies more than seven times beyond the next, as about one such sample in twenty does.
        JsonObject template = EngineRuns.Parse(Golden.Value.Writer, ResourceKind.LabObservation).First(observation => Code(observation) == "2345-7");
        double[] values = [.. Enumerable.Range(0, 200).Select(i => Math.Round(10 * Math.Exp(2 * Normal((22 * 100_000UL) + (ulong)i)), 2))];
        List<CorpusRecord> records = [.. values.Select((value, i) => Glucose(template, i, $"p-{i}", value))];

        // Act
        JsonObject learned = Learn(EngineRuns.GoldenModel, records, new LearnOptions());

        // Assert
        double[] sorted = [.. values.Order()];
        (sorted[^1] / sorted[^2]).ShouldBeGreaterThan(FaultCensus.ImplausibleGap, "the sample's largest value is beyond the gap");
        ((double)learned["messiness"]!["faults"]!["ImplausibleValue"]!["LabObservation"]!).ShouldBe(0);
        ((double)learned["items"]!["lab"]!["2345-7"]!["values"]!["knots"]!.AsArray()[^1]!).ShouldBeGreaterThan(sorted[^2]);
    }

    [Fact]
    public void GivenEngineImplausibleReadingsOnAFiveLevelScale_WhenLearned_ThenTheyAreImplausibleAndOutOfTheTable()
    {
        // Arrange: the golden ED acuity item takes the values 1 to 5; the fault writes 50.
        EffectiveModel model = FaultModels.WithFaults(scale: 1, rate: 0.05, FaultKind.ImplausibleValue);

        // Act
        Corpus corpus = Corpus.Of(model, Patients);

        // Assert
        ((double)corpus.Learned["messiness"]!["faults"]!["ImplausibleValue"]!["EdObservation"]!).ShouldBe(0.05, 0.02);
        corpus.Merged.Items.EdTriage["75636-1"].Values.Knots!.ShouldAllBe(knot => knot <= 5);
    }

    [Fact]
    public void GivenAThinRest_WhenLearned_ThenAFarValueIsNotImplausible()
    {
        // Arrange: four distinct values then one ten times beyond them, for 300 patients.
        JsonObject template = EngineRuns.Parse(Golden.Value.Writer, ResourceKind.LabObservation).First(observation => Code(observation) == "2345-7");
        List<CorpusRecord> records = [];
        for (int p = 0; p < 300; p++)
        {
            records.Add(Glucose(template, records.Count, $"p-{p}", p % 10 == 0 ? 40 : 1 + (p % 4)));
        }

        // Act
        JsonObject learned = Learn(EngineRuns.GoldenModel, records, new LearnOptions());

        // Assert
        ((double)learned["messiness"]!["faults"]!["ImplausibleValue"]!["LabObservation"]!).ShouldBe(0);
    }

    [Fact]
    public void GivenAnAntibioticWithIntermediateResultsForFewPatients_WhenLearned_ThenItsEntryIsWithheldWhole()
    {
        // Arrange: three patients' ampicillin results become I, a share resting on too few patients.
        Corpus golden = Golden.Value;
        HashSet<string> few = [.. PatientReferences(golden.Writer, ResourceKind.MicrobiologySusceptibilityObservation, "18864-9").Take(3)];
        CorpusRecord[] records =
        [
            .. Records(golden.Writer, ResourceKind.MicrobiologySusceptibilityObservation, observation =>
            {
                if (Code(observation) == "18864-9" && few.Contains((string)observation["subject"]!["reference"]!))
                {
                    observation["interpretation"]![0]!["coding"]![0]!["code"] = "I";
                }
            }),
        ];

        // Act
        JsonObject learned = Learn(golden.Model, records, new LearnOptions());

        // Assert
        JsonObject antibiotics = learned["items"]!["antibiotic"]!.AsObject();
        antibiotics.ContainsKey("18864-9").ShouldBeFalse();
        antibiotics.ContainsKey("18906-8").ShouldBeTrue();
        ((long)learned["support"]!["items"]!["suppressedCells"]!).ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenOrganismsWithoutCodes_WhenLearned_ThenCulturePositivityStillCountsThem()
    {
        // Arrange
        Corpus golden = Golden.Value;
        CorpusRecord[] records = [.. Records(golden.Writer, ResourceKind.MicrobiologyOrganismObservation, organism => organism.Remove("valueCodeableConcept"))];

        // Act
        JsonObject learned = Learn(golden.Model, records, new LearnOptions());

        // Assert
        learned["items"]!["organism"].ShouldBeNull();
        foreach (string code in golden.Model.Model.Items.MicroTest.Keys)
        {
            ((double)learned["items"]!["microTest"]![code]!["positivity"]!).ShouldBe((double)golden.Learned["items"]!["microTest"]![code]!["positivity"]!);
        }
    }

    [Fact]
    public void GivenUnitVariants_WhenLearned_ThenVariantsCountAsTheirUnitAndOnlyDistinctUnitsHaveShares()
    {
        // Arrange: glucose results of about 30% of patients say mmol/L as text alone (another unit), of a further 20% mg/dl
        // as text alone (a variant of the item's unit), and of three patients MG/DL with the UCUM code kept (a variant the
        // code identifies).
        Corpus golden = Golden.Value;
        string[] patients = [.. PatientReferences(golden.Writer, ResourceKind.LabObservation, "2345-7")];
        HashSet<string> otherUnit = [.. patients.Where(patient => StableHash.Hash64(patient, 1) % 10 < 3)];
        HashSet<string> lowerCase = [.. patients.Where(patient => StableHash.Hash64(patient, 1) % 10 is 3 or 4)];
        HashSet<string> upperCase = [.. patients.Where(patient => StableHash.Hash64(patient, 1) % 10 > 4).Take(3)];
        long other = 0;
        long total = 0;
        CorpusRecord[] records =
        [
            .. Records(golden.Writer, ResourceKind.LabObservation, observation =>
            {
                if (Code(observation) != "2345-7")
                {
                    return;
                }

                if (observation["valueQuantity"]?.AsObject() is not { } quantity)
                {
                    return;
                }

                total++;
                string patient = (string)observation["subject"]!["reference"]!;

                if (upperCase.Contains(patient))
                {
                    quantity["unit"] = "MG/DL";
                }
                else if (lowerCase.Contains(patient) || otherUnit.Contains(patient))
                {
                    quantity["unit"] = otherUnit.Contains(patient) ? "mmol/L" : "mg/dl";
                    quantity.Remove("system");
                    quantity.Remove("code");
                    other += otherUnit.Contains(patient) ? 1 : 0;
                }
            }),
        ];

        // Act
        JsonObject learned = Learn(golden.Model, records, new LearnOptions());

        // Assert
        learned["items"]!["lab"]!["2345-7"]!["unit"]!.GetValue<string>().ShouldBe("mg/dL");
        JsonNode units = learned["support"]!["items"]!["units"]!["lab"]!["2345-7"]!;
        units.AsObject().Select(entry => entry.Key).ShouldBe(["mg/dL", "mmol/L"]);
        ((double)units["mmol/L"]!).ShouldBe(SectionCells.Round((double)other / total, SectionCells.ShareDecimals));
        ((double)units["mg/dL"]!).ShouldBe((double)(total - other) / total, 0.0002);
        learned.ToJsonString().ShouldNotContain("MG/DL", Case.Sensitive);
        learned.ToJsonString().ShouldNotContain("mg/dl", Case.Sensitive);

        // The variants are a fault; a second unit of one item is messy in a way the catalogue does not name.
        ((double)learned["messiness"]!["faults"]!["UnitVariant"]!["LabObservation"]!).ShouldBeGreaterThan(0);
        ((long)learned["support"]!["messiness"]!["unclassified"]!["LabObservation.valueQuantity.unit"]!).ShouldBe(other);
    }

    [Fact]
    public void GivenRangesOnSomeResultsOnly_WhenLearned_ThenTheirRangeIsLearnedAndDisagreeingRangesAreNot()
    {
        // Arrange: every other glucose result loses its range, and one sodium result carries a range of its own.
        Corpus golden = Golden.Value;
        int glucose = 0;
        bool sodiumChanged = false;
        CorpusRecord[] records =
        [
            .. Records(golden.Writer, ResourceKind.LabObservation, observation =>
            {
                if (Code(observation) == "2345-7" && glucose++ % 2 == 0)
                {
                    observation.Remove("referenceRange");
                }
                else if (Code(observation) == "2951-2" && !sodiumChanged)
                {
                    observation["referenceRange"]![0]!["low"]!["value"] = 130;
                    sodiumChanged = true;
                }
            }),
        ];
        ItemSpec spec = golden.Model.Model.Items.Lab["2345-7"];

        // Act
        JsonObject learned = Learn(golden.Model, records, new LearnOptions());

        // Assert
        JsonNode item = learned["items"]!["lab"]!["2345-7"]!;
        ((double)item["referenceLow"]!).ShouldBe(spec.ReferenceLow!.Value);
        ((double)item["referenceHigh"]!).ShouldBe(spec.ReferenceHigh!.Value);
        learned["items"]!["lab"]!["2951-2"]!.AsObject().ContainsKey("referenceLow").ShouldBeFalse();
        ((long)learned["support"]!["items"]!["inconsistentReferenceRanges"]!).ShouldBe(1);
    }

    [Fact]
    public void GivenDisplayVariantAndCodeBelowTheThreshold_WhenLearned_ThenNeitherAppearsAnywhere()
    {
        // Arrange: three patients' heart rates carry a variant display, and three patients' sodium results a rare code.
        Corpus golden = Golden.Value;
        HashSet<string> variant = [.. PatientReferences(golden.Writer, ResourceKind.IcuChartObservation, "8867-4").Take(3)];
        HashSet<string> rare = [.. PatientReferences(golden.Writer, ResourceKind.LabObservation, "2951-2").Take(3)];
        CorpusRecord[] records =
        [
            .. Records(golden.Writer, kind => kind switch
            {
                ResourceKind.IcuChartObservation => observation =>
                {
                    if (Code(observation) == "8867-4" && variant.Contains((string)observation["subject"]!["reference"]!))
                    {
                        observation["code"]!["coding"]![0]!["display"] = "Heart rate, manually counted";
                    }
                },
                ResourceKind.LabObservation => observation =>
                {
                    if (Code(observation) == "2951-2" && rare.Contains((string)observation["subject"]!["reference"]!))
                    {
                        observation["code"]!["coding"]![0]!["code"] = "99999-9";
                        observation["code"]!["coding"]![0]!["display"] = "A rarely ordered assay";
                    }
                },
                _ => null,
            }),
        ];

        // Act
        JsonObject learned = Learn(golden.Model, records, new LearnOptions());

        // Assert
        string json = learned.ToJsonString();
        json.ShouldNotContain("manually counted");
        json.ShouldNotContain("99999-9");
        json.ShouldNotContain("rarely ordered");
        learned["items"]!["chart"]!["8867-4"]!["display"]!.GetValue<string>().ShouldBe("Heart rate");
        ((long)learned["support"]!["items"]!["suppressedCells"]!).ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenAFewOverPreciseValues_WhenLearned_ThenDecimalsFollowNinetyNinePercentOfValues()
    {
        // Arrange: every 200th glucose result (0.5%) gains three decimals; every potassium result gains one more (decimal
        // arithmetic, so the JSON text has exactly those digits).
        Corpus golden = Golden.Value;
        int seen = 0;
        CorpusRecord[] records =
        [
            .. Records(golden.Writer, ResourceKind.LabObservation, observation =>
            {
                if (observation["valueQuantity"] is not { } quantity)
                {
                    return;
                }

                if (Code(observation) == "2345-7" && seen++ % 200 == 0)
                {
                    quantity["value"] = (decimal)(double)quantity["value"]! + 0.125m;
                }
                else if (Code(observation) == "2823-3")
                {
                    quantity["value"] = (decimal)(double)quantity["value"]! + 0.05m;
                }
            }),
        ];

        // Act
        JsonObject learned = Learn(golden.Model, records, new LearnOptions());

        // Assert
        ((int)learned["items"]!["lab"]!["2345-7"]!["decimals"]!).ShouldBe(0);
        ((int)learned["items"]!["lab"]!["2823-3"]!["decimals"]!).ShouldBe(2);
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenCatalogsPickedWithReplacementMatchTheModelWithinBinomialBounds()
    {
        // Arrange
        Corpus corpus = Golden.Value;
        ItemsSection model = corpus.Model.Model.Items;
        (string Name, IReadOnlyDictionary<string, double> Weights, ResourceKind Kind)[] catalogs =
        [
            ("procedure", Weights(model.Procedure), ResourceKind.HospitalProcedure),
            ("edProcedure", Weights(model.EdProcedure), ResourceKind.EdProcedure),
            ("icuProcedure", Weights(model.IcuProcedure), ResourceKind.IcuProcedure),
            ("datetimeEvent", Weights(model.DatetimeEvent), ResourceKind.IcuProcedureDatetimeObservation),
            ("microTest", model.MicroTest.ToDictionary(entry => entry.Key, entry => entry.Value.Weight), ResourceKind.MicrobiologyTestObservation),
        ];

        // Act / Assert
        foreach ((string name, IReadOnlyDictionary<string, double> weights, ResourceKind kind) in catalogs)
        {
            int picks = corpus.Writer.Get(kind).Count;
            picks.ShouldBeGreaterThan(300, name);
            AssertShares(corpus.Learned, name, weights, (code, share) => (Z99 * Math.Sqrt(share * (1 - share) / picks)) + 0.00005);
        }

        foreach ((string code, CodedItemSpec spec) in model.Procedure)
        {
            corpus.Merged.Items.Procedure[code].Display.ShouldBe(spec.Display);
        }

        foreach ((string code, MicroTestSpec spec) in model.MicroTest)
        {
            JsonNode learned = corpus.Learned["items"]!["microTest"]![code]!;
            learned["display"]!.GetValue<string>().ShouldBe(spec.Display);
            learned["specimenType"]!.GetValue<string>().ShouldBe(spec.SpecimenType);
            learned["specimenDisplay"]!.GetValue<string>().ShouldBe(spec.SpecimenDisplay);
        }
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenCatalogsPickedWithoutRepeatsRecoverTheModelsWeightsNotTheirFlattenedFrequencies()
    {
        // Arrange: these catalogs never repeat a code within a parent, which flattens raw frequencies toward uniform.
        Corpus corpus = Golden.Value;
        ItemsSection model = corpus.Model.Model.Items;
        (string Name, IReadOnlyDictionary<string, double> Weights)[] catalogs =
        [
            ("diagnosis", Weights(model.Diagnosis)),
            ("homeMedication", Weights(model.HomeMedication)),
            ("organism", Weights(model.Organism)),
            ("antibiotic", model.Antibiotic.ToDictionary(entry => entry.Key, entry => entry.Value.Weight)),
        ];

        // Act / Assert: within the estimator's approximation (see DistinctPickWeights) and sampling noise.
        foreach ((string name, IReadOnlyDictionary<string, double> weights) in catalogs)
        {
            AssertShares(corpus.Learned, name, weights, (_, _) => 0.03);
        }

        // The heaviest diagnosis is picked into most encounters, so its raw frequency share falls well below its weight.
        double topShare = 4.0 / 17;
        ((double)corpus.Learned["items"]!["diagnosis"]!["I10"]!["weight"]!).ShouldBe(topShare, 0.02);
        FrequencyShare(corpus.Writer, [ResourceKind.HospitalCondition, ResourceKind.EdCondition], "I10").ShouldBeLessThan(topShare - 0.025);
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenAntibioticResistanceIsWithinBinomialBoundsOfTheModel()
    {
        // Arrange
        Corpus corpus = Golden.Value;
        Dictionary<string, int> tested = corpus.Writer.Get(ResourceKind.MicrobiologySusceptibilityObservation)
            .Select(bytes => Code(JsonNode.Parse(bytes)!.AsObject()))
            .GroupBy(code => code)
            .ToDictionary(group => group.Key, group => group.Count());

        // Act / Assert
        foreach ((string code, AntibioticSpec spec) in corpus.Model.Model.Items.Antibiotic)
        {
            JsonNode learned = corpus.Learned["items"]!["antibiotic"]![code]!;
            tested[code].ShouldBeGreaterThan(100, code);
            learned["display"]!.GetValue<string>().ShouldBe(spec.Display, code);
            ((double)learned["resistant"]!).ShouldBe(spec.Resistant, (Z99 * Math.Sqrt(spec.Resistant * (1 - spec.Resistant) / tested[code])) + 0.00005, code);
            ((double)learned["intermediate"]!).ShouldBe(0, code);
        }
    }

    [Fact]
    public void GivenPerTestPositivity_WhenLearned_ThenEachTestsPositivityIsWithinBinomialBoundsOfTheModel()
    {
        // Arrange
        Corpus corpus = Corpus.Of(EngineRuns.Patched("""{"items":{"microTest":{"600-7":{"positivity":0.15},"630-4":{"positivity":0.55}}}}"""), Patients);
        Dictionary<string, int> tests = corpus.Writer.Get(ResourceKind.MicrobiologyTestObservation)
            .Select(bytes => Code(JsonNode.Parse(bytes)!.AsObject()))
            .GroupBy(code => code)
            .ToDictionary(group => group.Key, group => group.Count());

        // Act / Assert
        foreach ((string code, MicroTestSpec spec) in corpus.Model.Model.Items.MicroTest)
        {
            double expected = spec.Positivity!.Value;
            tests[code].ShouldBeGreaterThan(300, code);
            ((double)corpus.Learned["items"]!["microTest"]![code]!["positivity"]!).ShouldBe(expected, (Z99 * Math.Sqrt(expected * (1 - expected) / tests[code])) + 0.00005, code);
        }
    }

    [Fact]
    public void GivenFormularyWithoutCompounds_WhenLearned_ThenDrugWeightsAreWithinBinomialBoundsOfTheModel()
    {
        // Arrange: piperacillin is picked on its own once the compound is gone.
        Corpus corpus = Corpus.Of(EngineRuns.Patched("""{"items":{"compound":null,"drug":{"8339":{"weight":1}}}}"""), Patients);
        int picks = new[] { ResourceKind.MedicationRequest, ResourceKind.EdMedicationDispense, ResourceKind.IcuMedicationAdministration }
            .Sum(kind => corpus.Writer.Get(kind).Count);

        // Act / Assert
        AssertShares(
            corpus.Learned,
            "drug",
            corpus.Model.Model.Items.Drug.Where(entry => entry.Value.Weight > 0).ToDictionary(entry => entry.Key, entry => entry.Value.Weight),
            (_, share) => (Z99 * Math.Sqrt(share * (1 - share) / picks)) + 0.00005);
        corpus.Merged.Items.Drug["161"].Display.ShouldBe("acetaminophen");
        ((bool)corpus.Learned["support"]!["items"]!["formulary"]!["learned"]!).ShouldBeTrue();
    }

    [Fact]
    public void GivenFormularyWithACompound_WhenLearned_ThenDrugWeightsAreNotLearnedAndCompoundPicksAreCounted()
    {
        // Arrange
        Corpus corpus = Golden.Value;

        // Act
        JsonNode formulary = corpus.Learned["support"]!["items"]!["formulary"]!;

        // Assert
        corpus.Learned["items"]!["drug"].ShouldBeNull();
        ((bool)formulary["learned"]!).ShouldBeFalse();
        ((long)formulary["compoundPicks"]!).ShouldBeGreaterThan(0);
        ((long)formulary["unresolvedPicks"]!).ShouldBe(0);
    }

    [Fact]
    public void GivenGoldenCorpus_WhenLearned_ThenLayerLoadsOverTheDefaultModelAndHoldsNoIdentifiers()
    {
        // Arrange
        Corpus corpus = Golden.Value;

        // Act
        // Panels are learned for the generating (golden) model's panel definitions, which differ from the default's.
        JsonObject layer = corpus.Learned.DeepClone().AsObject();
        layer.Remove("panels");
        EffectiveModel loaded = ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("learned", layer)]);

        // Assert
        loaded.Model.Items.Lab["718-7"].Values.Knots.ShouldBe(corpus.Merged.Items.Lab["718-7"].Values.Knots);
        JsonNode support = corpus.Learned["support"]!["items"]!;
        ((long)support["uncodedRecords"]!).ShouldBe(0);
        // Text results and results not performed are measured records without a value.
        ((long)support["recordsWithoutValue"]!).ShouldBe(MeasuredCatalogs.Sum(catalog => corpus.Writer.Get(catalog.Kind).Count(result => result.AsSpan().IndexOf("\"valueQuantity\""u8) < 0)));
        ((long)support["recordsWithoutValue"]!).ShouldBeGreaterThan(0);
        ((long)support["inconsistentReferenceRanges"]!).ShouldBe(0);
        string json = corpus.Learned["items"]!.ToJsonString();
        json.ShouldNotContain("Patient/");
        json.ShouldNotContain("Observation/");
        json.ShouldNotContain("Specimen/");
        json.ShouldNotContain("Medication/");
    }

    [Fact]
    public void GivenSameRecordsShuffledAcrossFiles_WhenLearned_ThenIdenticalItems()
    {
        // Arrange: every fault, duplicate groups included, beside a 2% sentinel spike drawn as data.
        EffectiveModel model = EngineRuns.FaultPatched(SpikePatch("2345-7", 0.02, 999999));
        List<CorpusRecord> records = [.. Records(EngineRuns.GenerateRun(model, Seed, 0, 600), _ => null)];
        CorpusRecord[] shuffled =
        [
            .. records.Select((record, index) => (Record: record, Order: StableHash.Mix((ulong)index + 3)))
                .OrderBy(pair => pair.Order)
                .Select((pair, line) => new CorpusRecord($"part-{line % 4}.ndjson", line + 1, pair.Record.Json)),
        ];

        // Act
        // A threshold of 5 lets the spike's few patients through at this size.
        string inOrder = Learn(model, records, new LearnOptions(MinPatientsPerCell: 5)).ToJsonString();
        string outOfOrder = Learn(model, shuffled, new LearnOptions(MinPatientsPerCell: 5)).ToJsonString();

        // Assert
        outOfOrder.ShouldBe(inOrder);
        inOrder.ShouldContain("\"items\"");
        inOrder.ShouldContain("\"SentinelValue\"");
    }

    [Fact]
    public void GivenCorpusThinnerThanTheCellThreshold_WhenLearned_ThenNoItemIsWrittenAndCellsAreCounted()
    {
        // Arrange / Act
        Corpus corpus = Corpus.Of(EngineRuns.GoldenModel, 5);

        // Assert
        corpus.Learned["items"].ShouldBeNull();
        ((long)corpus.Learned["support"]!["items"]!["suppressedCells"]!).ShouldBeGreaterThan(0);
        ((long)corpus.Learned["support"]!["items"]!["records"]!).ShouldBeGreaterThan(0);
    }

    private static void AssertShares(JsonObject learned, string name, IReadOnlyDictionary<string, double> weights, Func<string, double, double> tolerance)
    {
        double total = weights.Values.Sum();
        JsonObject catalog = learned["items"]![name]!.AsObject();
        catalog.Select(entry => entry.Key).ShouldBe(weights.Where(entry => entry.Value > 0).Select(entry => entry.Key).Order(StringComparer.Ordinal));
        foreach ((string code, double weight) in weights.Where(entry => entry.Value > 0))
        {
            double share = weight / total;
            ((double)catalog[code]!["weight"]!).ShouldBe(share, tolerance(code, share), $"{name}.{code}");
        }
    }

    private static IReadOnlyDictionary<string, double> Weights(IReadOnlyDictionary<string, CodedItemSpec> catalog) =>
        catalog.ToDictionary(entry => entry.Key, entry => entry.Value.Weight);

    private static IReadOnlyDictionary<string, ItemSpec> Catalog(ItemsSection items, string name) =>
        items.MeasuredCatalogs().Single(catalog => catalog.Name == name).Catalog;

    // The learned distribution sampled on an even grid of probabilities, rounded as the engine rounds.
    private static IEnumerable<double> Grid(ItemSpec item)
    {
        IDistribution distribution = DistributionFactory.Create(item.Values, "$");
        return Enumerable.Range(0, GridSize).Select(k => Math.Round(distribution.Sample((k + 0.5) / GridSize), item.Decimals, MidpointRounding.AwayFromZero));
    }

    private static IEnumerable<double> Values(InMemoryResourceWriter writer, ResourceKind kind, string code) =>
        EngineRuns.Parse(writer, kind).Where(observation => Code(observation) == code && observation.ContainsKey("valueQuantity"))
            .Select(observation => (double)observation["valueQuantity"]!["value"]!);

    private static IEnumerable<string> PatientReferences(InMemoryResourceWriter writer, ResourceKind kind, string code) =>
        EngineRuns.Parse(writer, kind).Where(observation => Code(observation) == code).Select(observation => (string)observation["subject"]!["reference"]!).Distinct().Order(StringComparer.Ordinal);

    private static double FrequencyShare(InMemoryResourceWriter writer, ResourceKind[] kinds, string code)
    {
        string[] codes = [.. kinds.SelectMany(kind => EngineRuns.Parse(writer, kind)).Select(Code)];
        return (double)codes.Count(c => c == code) / codes.Length;
    }

    private static string Code(JsonObject resource) => (string)resource["code"]!["coding"]![0]!["code"]!;

    // A standard normal draw from index i, deterministic (Box-Muller over two hashed uniforms in (0, 1)).
    private static double Normal(ulong i)
    {
        double u1 = ((StableHash.Mix((2 * i) + 1) >> 11) + 0.5) / (1UL << 53);
        double u2 = ((StableHash.Mix((2 * i) + 2) >> 11) + 0.5) / (1UL << 53);
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    // A copy of a glucose result as record line, for one patient and value.
    private static CorpusRecord Glucose(JsonObject template, int line, string patient, double value) =>
        Glucose(template, line, patient, JsonValue.Create(value));

    // As above with the value as a JSON number node, so a parsed node keeps its written text (trailing zeros included).
    private static CorpusRecord Glucose(JsonObject template, int line, string patient, JsonNode value)
    {
        JsonObject observation = template.DeepClone().AsObject();
        observation["id"] = $"glucose-{line}";
        observation["identifier"]![0]!["value"] = $"glucose-{line}";
        observation["subject"]!["reference"] = $"Patient/{patient}";
        observation["valueQuantity"]!["value"] = value;
        return new CorpusRecord("lab.ndjson", line + 1, Encoding.UTF8.GetBytes(observation.ToJsonString()));
    }

    private static string SpikePatch(string code, double weight, double spike) => SpikePatch(code, (weight, spike));

    // A lab item as its golden table with a const spike per (weight, value), in order.
    private static string SpikePatch(string code, params (double Weight, double Value)[] spikes)
    {
        IReadOnlyList<double> knots = EngineRuns.GoldenModel.Model.Items.Lab[code].Values.Knots!;
        var patch = new JsonObject
        {
            ["items"] = new JsonObject
            {
                ["lab"] = new JsonObject
                {
                    [code] = new JsonObject
                    {
                        ["values"] = new JsonObject
                        {
                            ["family"] = "mixture",
                            ["knots"] = null,
                            ["components"] = new JsonArray(
                            [
                                new JsonObject { ["weight"] = 1 - spikes.Sum(spike => spike.Weight), ["distribution"] = new JsonObject { ["family"] = "quantiles", ["knots"] = new JsonArray([.. knots.Select(knot => (JsonNode)knot)]) } },
                                .. spikes.Select(spike => new JsonObject { ["weight"] = spike.Weight, ["distribution"] = new JsonObject { ["family"] = "const", ["value"] = spike.Value } }),
                            ]),
                        },
                    },
                },
            },
        };
        return patch.ToJsonString();
    }

    private static IEnumerable<CorpusRecord> Records(InMemoryResourceWriter writer, ResourceKind edited, Action<JsonObject> edit) =>
        Records(writer, kind => kind == edited ? edit : null);

    // Every record of every kind, each kind's records passed through its edit (if any) before serialization.
    private static IEnumerable<CorpusRecord> Records(InMemoryResourceWriter writer, Func<ResourceKind, Action<JsonObject>?> edits) =>
        ResourceKinds.All.SelectMany(info =>
        {
            Action<JsonObject>? edit = edits(info.Kind);
            return writer.Get(info.Kind).Select((json, line) =>
            {
                if (edit is null)
                {
                    return new CorpusRecord($"{info.PathSegment}.ndjson", line + 1, json);
                }

                JsonObject resource = JsonNode.Parse(json)!.AsObject();
                edit(resource);
                return new CorpusRecord($"{info.PathSegment}.ndjson", line + 1, Encoding.UTF8.GetBytes(resource.ToJsonString()));
            });
        });

    private static JsonObject Learn(EffectiveModel model, IEnumerable<CorpusRecord> records, LearnOptions options)
    {
        var learner = new ModelLearner(KindMap.ForEngine(model), options, model.Model);
        foreach (CorpusRecord record in records)
        {
            learner.Observe(record);
        }

        return learner.Complete();
    }

    private sealed record Corpus(EffectiveModel Model, InMemoryResourceWriter Writer, JsonObject Learned, CohortModel Merged)
    {
        public static Corpus Of(EffectiveModel model, int patients, LearnOptions? options = null)
        {
            InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, patients);
            JsonObject learned = Learn(model, Records(writer, _ => null), options ?? new LearnOptions());

            // Merged over the generating model so every learned entry is read exactly as the engine would read it.
            CohortModel merged = ModelLoader.Load([new ModelLayer("generating", model.Merged), new ModelLayer("learned", learned)]).Model;
            return new Corpus(model, writer, learned, merged);
        }
    }
}
