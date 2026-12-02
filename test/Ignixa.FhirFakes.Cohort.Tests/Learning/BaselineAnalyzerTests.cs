// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// The baseline analyzer's lag-1 estimate on stay mixes where the within-patient demeaned ratio is not monotone in φ: a
/// single-value stay beside a stay of 8 or 20 values. The corpus is drawn straight from the model the analyzer assumes
/// (<c>z = √s·b + √(1 − s)·e</c>, e a stationary AR(1) chain restarted per stay), large enough that sampling noise is
/// about a hundredth, so a wrong root (several tenths off) shows. Two rows check unique roots: a folding mix below its
/// fold, and a mix without one.
/// </summary>
public class BaselineAnalyzerTests
{
    private const string Code = "718-7";
    private const int Patients = 8000;
    private const double Share = 0.5;

    [Theory]
    [InlineData("70:8;30:1,8", 0.95)]
    [InlineData("50:1,8;50:1,1,8", 0.90)]
    [InlineData("50:1,8;50:1,1,8", 0.95)]
    [InlineData("100:1,20", 0.95)]
    [InlineData("100:1,8", 0.99)]
    [InlineData("100:1,8", 0.6)]
    [InlineData("100:3,4", 0.95)]
    public void GivenStayMixWhoseDemeanedRatioFolds_WhenLearned_ThenLag1IsTheTrueRootNotTheSmallest(string mix, double lag1)
    {
        // Arrange
        IReadOnlyList<CorpusRecord> records = Corpus(Mixes(mix), lag1, seed: 7);

        // Act
        JsonObject learned = Learn(records);

        // Assert
        ((double)learned["baselines"]![Code]!["lag1"]!).ShouldBe(lag1, 0.05, mix);
        ((double)learned["baselines"]![Code]!["betweenPatientShare"]!).ShouldBe(Share, 0.05, mix);
    }

    [Fact]
    public void GivenPatientsWithOnlyTwoMeasurements_WhenLearned_ThenTheBaselineRestsOnThePatientsInformingItsLag()
    {
        // Arrange: half of 100 patients have a stay of two values, whose demeaned pair carries nothing about φ.
        IReadOnlyList<CorpusRecord> records = Corpus(Mixes("50:2;50:3"), lag1: 0.5, seed: 7, patients: 100);

        // Act
        JsonObject learned = Learn(records);

        // Assert
        learned["baselines"]![Code].ShouldNotBeNull();
        ((long)learned["support"]!["baselines"]!["cells"]![$"$.baselines.{Code}"]!["patients"]!).ShouldBe(50);
    }

    [Fact]
    public void GivenTooFewPatientsInformingTheLag_WhenLearned_ThenTheBaselineIsSuppressedHoweverManyHaveAPair()
    {
        // Arrange: 100 patients with a within-stay pair, only 9 of them with a third value.
        IReadOnlyList<CorpusRecord> records = Corpus(Mixes("91:2;9:3"), lag1: 0.5, seed: 7, patients: 100);

        // Act
        JsonObject learned = Learn(records);

        // Assert
        learned["baselines"].ShouldBeNull();
        ((long)learned["support"]!["baselines"]!["suppressedCells"]!).ShouldBe(1);
    }

    // "70:8;30:1,8": 70% of patients have one stay of 8 values, 30% a stay of 1 and a stay of 8.
    private static (int Percent, int[] Stays)[] Mixes(string mix) =>
        [.. mix.Split(';').Select(part => part.Split(':')).Select(part => (int.Parse(part[0], CultureInfo.InvariantCulture), part[1].Split(',').Select(length => int.Parse(length, CultureInfo.InvariantCulture)).ToArray()))];

    private static List<CorpusRecord> Corpus((int Percent, int[] Stays)[] mixes, double lag1, int seed, int patients = Patients)
    {
        double innovation = Math.Sqrt(1 - (lag1 * lag1));
        var start = new DateTime(2150, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        List<CorpusRecord> records = [];
        for (int patient = 0; patient < patients; patient++)
        {
            int[] stays = Configuration(mixes, patient);
            double baseline = Normal(seed, patient, 0, 0);
            for (int stay = 0; stay < stays.Length; stay++)
            {
                double e = Normal(seed, patient, stay + 1, 0);
                for (int t = 0; t < stays[stay]; t++)
                {
                    if (t > 0)
                    {
                        e = (lag1 * e) + (innovation * Normal(seed, patient, stay + 1, t));
                    }

                    double z = (Math.Sqrt(Share) * baseline) + (Math.Sqrt(1 - Share) * e);
                    string time = start.AddDays(10 * stay).AddHours(t).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                    string json = string.Create(
                        CultureInfo.InvariantCulture,
                        $$"""{"resourceType":"Observation","code":{"coding":[{"code":"{{Code}}"}]},"valueQuantity":{"value":{{z:F8}}},"subject":{"reference":"Patient/p{{patient}}"},"encounter":{"reference":"Encounter/p{{patient}}-s{{stay}}"},"effectiveDateTime":"{{time}}"}""");
                    records.Add(new CorpusRecord("lab.ndjson", records.Count + 1, Encoding.UTF8.GetBytes(json)));
                }
            }
        }

        return records;
    }

    // The patient's stay lengths: mixes take consecutive percentiles of patient indices, so every mix holds its share.
    private static int[] Configuration((int Percent, int[] Stays)[] mixes, int patient)
    {
        int percentile = patient % 100;
        foreach ((int percent, int[] stays) in mixes)
        {
            if (percentile < percent)
            {
                return stays;
            }

            percentile -= percent;
        }

        throw new ArgumentException("The mix's percents do not add up to 100.", nameof(mixes));
    }

    // A standard normal draw addressed by (patient, scope, slot), as the engine draws.
    private static double Normal(int seed, int patient, int scope, int slot) =>
        DeterministicMath.NormalQuantile(Math.Clamp(KeyedRandom.Uniform(new DrawKey((ulong)seed, patient, 0, (ulong)scope, (ulong)slot)), 1e-12, 1 - 1e-12));

    // Every sampled value of the item, so the estimate rests on the whole corpus.
    private static JsonObject Learn(IEnumerable<CorpusRecord> records)
    {
        var faults = new FaultCensus(new LearnOptions());
        var learner = new ModelLearner(KindMap.Parse("""{"byFile":{"lab":"LabObservation"}}"""u8), new LearnOptions(), [new BaselineAnalyzer(faults, valueBudget: 1 << 20)], faults);
        foreach (CorpusRecord record in records)
        {
            learner.Observe(record);
        }

        return learner.Complete();
    }
}
