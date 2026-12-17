// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.Cohort.Tests.Verification;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Messiness;

/// <summary>
/// The fault catalogue is closed end to end: at five times the rates, every fault the engine records is a
/// catalogued fault of the kind it is recorded on, and the learner, reading the output's bytes, finds nothing it cannot
/// classify as one.
/// </summary>
public class ClosedCatalogueTests
{
    private const ulong Seed = 7;
    private const int Patients = 1000;

    private const string ThinDefault = """
        { "volumes": { "chart": { "density": 0.05 }, "lab": { "density": 0.1 }, "medication": { "density": 0.1 }, "icuMedication": { "density": 0.1 }, "output": { "density": 0.1 } } }
        """;

    public static TheoryData<string> Models => ["default", "golden-faults"];

    [Theory]
    [MemberData(nameof(Models))]
    public void GivenAnyModel_WhenGenerated_ThenOnlyCatalogueFaultsOccur(string name)
    {
        // Arrange
        EffectiveModel model = name == "default" ? VerifierSamples.Patched(ModelLoader.LoadDefault(), ThinDefault) : EngineRuns.FaultGoldenModel;
        EffectiveModel scaled = VerifierSamples.Patched(model, """{ "messiness": { "scale": 5 } }""");
        var ledger = new RecordingFaultLedger();

        // Act
        (JsonObject learned, _) = VerifierSamples.LearnInProcess(scaled, model, Patients, Seed, new LearnOptions(), ledger);

        // Assert
        ledger.Records.Count.ShouldBeGreaterThan(1000);
        ledger.Records.Where(record => !FaultCatalogue.AppliesTo(record.Fault, record.Kind)).ShouldBeEmpty();
        learned["support"]!["unresolvedRecords"]!.GetValue<long>().ShouldBe(0);
        learned["support"]!["messiness"]!["unclassified"]!.AsObject().Select(entry => entry.Key).ShouldBeEmpty();
    }
}
