// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

// net10.0 only: the round trip costs about 90 s of CPU per tier, and it checks the learner and the engine, not the runtime;
// the goldens already pin identical bytes on both target frameworks.
#if NET10_0_OR_GREATER

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Verification;
using Ignixa.FhirFakes.Cohort.Verification;
using Shouldly;
using Xunit.Abstractions;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// The central correctness test of learning: <c>learn(generate(M)) ≈ M</c>. The shipped default model generates 10,000
/// patients at a fixed seed and at the model's own messiness (the default fault rates), streamed straight into the learner
/// with no files, and every section of the learned layer, fault rates included, is verified against the model with the
/// model's own thresholds. Once under the default fidelity, and once with labs and charting at the correlated tier so that
/// panel correlations and baselines carry real values: the learner keeps sentinel, implausible and noisy values and
/// duplicate copies out of them, so the faults do not bias them.
/// </summary>
/// <remarks>
/// <para>Chart density is 0.05. The other high-volume groups (labs, medication orders and their administrations, ICU
/// medications, ICU outputs) are thinned to a tenth so a tier's run takes a few minutes; both tiers are
/// generated and learned in parallel on first use. Every other group keeps its full density.</para>
/// <para>Skipped checks are listed in the test output. Only two reasons are expected: cells the learner suppressed below
/// <c>minPatientsPerCell</c> (rare cultures and their antibiotics, and the corrected status of microbiology results,
/// which too few patients show at a rate of one in a thousand), and the drug formulary, which is not learned from a
/// sample with compound picks. They are asserted exactly, so the gate cannot pass by skipping. No messiness is left
/// unclassified, so verify warns about nothing.</para>
/// </remarks>
public class RoundTripTests(ITestOutputHelper output)
{
    private const int Patients = 10_000;
    private const ulong Seed = 42;

    private const string ReferencesSection = "references";

    private const string DensityPatch = """
        {
          "volumes": {
            "chart": { "density": 0.05 },
            "lab": { "density": 0.1 },
            "medication": { "density": 0.1 },
            "icuMedication": { "density": 0.1 },
            "output": { "density": 0.1 }
          }
        }
        """;

    private const string Suppressed = "skipped: suppressed";

    // Every skip at this seed, the same under both tiers, in report order: the formulary, then cells below 10 patients (two
    // culture tests' positivity, eight rarely tested antibiotics' two shares, and the corrected-status rate of the three
    // microbiology result kinds, whose few corrected results rest on too few patients). Exact, so the gate cannot pass by
    // skipping more.
    private static readonly (string Path, string Note)[] ExpectedSkips =
    [
        ("$.items.drug", "skipped: the formulary is not learned from a sample with compound picks"),
        ("$.items.microTest.606-4.positivity", Suppressed),
        ("$.items.microTest.625-4.positivity", Suppressed),
        .. ((string[])["18879-7", "18893-8", "18895-3", "18908-4", "18928-2", "18943-1", "18996-9", "19000-9"])
            .SelectMany(code => new[] { ($"$.items.antibiotic.{code}.resistant", Suppressed), ($"$.items.antibiotic.{code}.intermediate", Suppressed) }),
        ("$.messiness.faults.CorrectedStatus.MicrobiologyTestObservation", Suppressed),
        ("$.messiness.faults.CorrectedStatus.MicrobiologyOrganismObservation", Suppressed),
        ("$.messiness.faults.CorrectedStatus.MicrobiologySusceptibilityObservation", Suppressed),
    ];

    // Every part the verifier checks: the model sections and the closed catalogue ($.support) by their JSONPaths, and the
    // integrity census, whose checks are named by reference path.
    private static readonly string[] Sections = ["population", "timeline", "topology", "volumes", "chains", "items", "panels", "baselines", "messiness", "support", ReferencesSection];

    private static readonly Lazy<IReadOnlyDictionary<string, RoundTrip>> RoundTrips = new(Run);

    [Theory]
    [InlineData(FidelitySection.Independent)]
    [InlineData(FidelitySection.Correlated)]
    public void GivenDefaultModel_WhenGeneratedThenLearned_ThenVerifiesPerSection(string tier)
    {
        // Arrange
        RoundTrip roundTrip = RoundTrips.Value[tier];

        // Act
        VerificationReport report = ModelVerifier.Verify(roundTrip.Model, roundTrip.Learned);

        // Assert
        VerificationCheck[] skipped = [.. report.Checks.Where(check => check.Status == CheckStatus.Skip)];
        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{tier}: {Patients} patients, {roundTrip.Records} records generated and learned in {roundTrip.Elapsed.TotalSeconds:0.0} s. {report.Summary()}"));
        foreach (VerificationCheck check in skipped)
        {
            output.WriteLine(check.ToString());
        }

        report.Checks.Where(check => check.Status == CheckStatus.Fail).ShouldBeEmpty(report.ToMarkdown());
        skipped.Select(check => (check.Path, check.Note!)).ShouldBe(ExpectedSkips);
        foreach (string section in Sections)
        {
            report.Checks.ShouldContain(check => check.Status == CheckStatus.Pass && Section(check) == section, section);
        }

        RecordedCells.Missing(report, roundTrip.Learned).ShouldBeEmpty();
        report.Checks.ShouldNotContain(check => check.Status == CheckStatus.Warn);
    }

    private static string Section(VerificationCheck check) =>
        check.Path.StartsWith("$.", StringComparison.Ordinal) ? check.Path.Split('.')[1] : ReferencesSection;

    // Both tiers at once, each on its own thread: the learner is single-threaded, so this halves the wall clock.
    private static IReadOnlyDictionary<string, RoundTrip> Run()
    {
        string[] tiers = [FidelitySection.Independent, FidelitySection.Correlated];
        var roundTrips = new RoundTrip[tiers.Length];
        Parallel.For(0, tiers.Length, i =>
        {
            EffectiveModel model = VerifierSamples.Patched(VerifierSamples.Patched(ModelLoader.LoadDefault(), DensityPatch), TierPatch(tiers[i]));
            var stopwatch = Stopwatch.StartNew();
            (JsonObject learned, long records) = VerifierSamples.LearnInProcess(model, model, Patients, Seed);
            roundTrips[i] = new RoundTrip(model, learned, records, stopwatch.Elapsed);
        });

        return tiers.Zip(roundTrips).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal);

        static string TierPatch(string tier) => new JsonObject { ["fidelity"] = new JsonObject { ["labs"] = tier, ["charting"] = tier } }.ToJsonString();
    }

    private sealed record RoundTrip(EffectiveModel Model, JsonObject Learned, long Records, TimeSpan Elapsed);
}
#endif
