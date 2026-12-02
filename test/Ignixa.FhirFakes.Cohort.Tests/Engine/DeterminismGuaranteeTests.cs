// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

/// <summary>
/// Guarantees 1, 3 and 4 of the determinism contract: output is a pure function of (model, seed,
/// patient index), independent of run length, run order and engine instance.
/// </summary>
public class DeterminismGuaranteeTests
{
    private const ulong Seed = 42;

    private static readonly string[] FiftyPatients = Run(Seed, 0..50);

    [Fact]
    public void GivenSameInputs_WhenGeneratedTwice_ThenIdenticalBytes() =>
        Run(Seed, 0..50).ShouldBe(FiftyPatients); // G1

    [Fact]
    public void GivenPrefix_WhenGeneratedAlone_ThenEqualsPrefixOfLargerRun() =>
        Run(Seed, 0..10).ShouldBe(FiftyPatients[..10]); // G3

    [Fact]
    public void GivenPatientI_WhenGeneratedAlone_ThenEqualsPatientIInRun() =>
        Run(Seed, 17..18).ShouldBe(FiftyPatients[17..18]); // G4

    [Fact]
    public void GivenPatientsInReverseOrder_WhenGeneratedByOneEngine_ThenEachEqualsItsRunOutput()
    {
        // Arrange
        string[] reversed = new string[10];
        CohortEngine engine = CohortEngine.Create(EngineRuns.GoldenModel, new EngineOptions(Seed));

        // Act
        for (int i = 9; i >= 0; i--)
        {
            var writer = new InMemoryResourceWriter();
            engine.GeneratePatient(i, writer);
            reversed[i] = EngineRuns.Render(writer);
        }

        // Assert
        reversed.ShouldBe(FiftyPatients[..10]);
    }

    [Fact]
    public void GivenDifferentSeeds_WhenGenerated_ThenOutputDiffers() =>
        Run(7, 0..10).ShouldNotBe(FiftyPatients[..10]);

    [Fact]
    public void GivenFiftyPatients_WhenGenerated_ThenEveryPatientEmitsResources() =>
        FiftyPatients.ShouldAllBe(patient => patient.Contains("\"resourceType\":\"Patient\""));

    private static string[] Run(ulong seed, Range patients) => EngineRuns.PerPatient(EngineRuns.GoldenModel, seed, patients);
}
