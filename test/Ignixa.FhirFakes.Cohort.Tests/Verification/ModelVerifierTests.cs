// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Verification;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Verification;

public class ModelVerifierTests
{
    [Fact]
    public void GivenSampleGeneratedFromTheModel_WhenVerifiedAgainstIt_ThenNoCheckFails()
    {
        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, VerifierSamples.Sample);

        // Assert
        report.Checks.Where(check => check.Status == CheckStatus.Fail).ShouldBeEmpty(report.ToMarkdown());
        report.Passed.ShouldBeTrue();
        report.Checks.Count(check => check.Status == CheckStatus.Pass).ShouldBeGreaterThan(100);
    }

    [Theory]
    [InlineData(VerificationThresholds.QuantilesName, "$.population.birthYear")]
    [InlineData(VerificationThresholds.QuantilesName, "$.topology.icuLosDays")]
    [InlineData(VerificationThresholds.QuantilesName, "$.items.lab.718-7.values")]
    [InlineData(VerificationThresholds.CountsName, "$.volumes.lab.counts.short")]
    [InlineData(VerificationThresholds.SharesName, "$.chains.requestToDispense.share")]
    [InlineData(VerificationThresholds.SharesName, "$.chains.testToOrganism.share")]
    [InlineData(VerificationThresholds.WeightsName, "$.population.gender")]
    [InlineData(VerificationThresholds.DistinctPickWeightsName, "$.items.diagnosis")]
    [InlineData(VerificationThresholds.SharesName, "$.topology.icuShare")]
    [InlineData(VerificationThresholds.CorrelationName, "$.panels.blood-count.correlation")]
    [InlineData(VerificationThresholds.BaselinesName, "$.baselines.718-7.betweenPatientShare")]
    [InlineData(VerificationThresholds.BaselinesName, "$.baselines.718-7.lag1")]
    [InlineData(VerificationThresholds.UnresolvedReferencesName, "Observation.specimen")]
    [InlineData(VerificationThresholds.UnclassifiedRecordsName, "$.support.unresolvedRecords")]
    [InlineData(VerificationThresholds.FaultRatesName, "$.messiness.faults.MissingUnit.IcuChartObservation")]
    [InlineData(VerificationThresholds.FaultRatesName, "$.messiness.faults.DroppedOptionalLink.HospitalEncounter")]
    [InlineData(VerificationThresholds.UnclassifiedFaultsName, "$.support.messiness.unclassified")]
    public void GivenSample_WhenVerified_ThenEachCheckKindIsMeasuredAndPasses(string name, string path)
    {
        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, VerifierSamples.Sample);

        // Assert
        VerificationCheck check = report.Checks.Single(c => c.Name == name && c.Path == path);
        check.Status.ShouldBe(CheckStatus.Pass, check.ToString());
        check.Measured.ShouldNotBeNull();
        check.Threshold.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(2)]
    public void GivenSampleGeneratedWithLabDensityScaled_WhenVerified_ThenOnlyTheLabVolumeChecksFail(double factor)
    {
        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, VerifierSamples.ScaledLabs(factor));

        // Assert
        VerificationCheck[] failed = [.. report.Checks.Where(check => check.Status == CheckStatus.Fail)];
        failed.ShouldNotBeEmpty();
        failed.ShouldAllBe(check => check.Name == VerificationThresholds.CountsName && check.Path.StartsWith("$.volumes.lab.", StringComparison.Ordinal));
        report.Passed.ShouldBeFalse();
    }

    [Fact]
    public void GivenCountsThresholdRaisedInTheModel_WhenTheDoubledLabSampleIsVerified_ThenItPasses()
    {
        // Arrange
        EffectiveModel lenient = VerifierSamples.Patched(VerifierSamples.Model, """{"support":{"verification":{"counts":100}}}""");

        // Act
        VerificationReport report = ModelVerifier.Verify(lenient, VerifierSamples.DoubledLabs);

        // Assert
        report.Passed.ShouldBeTrue(report.ToMarkdown());
        report.Checks.Where(check => check.Name == VerificationThresholds.CountsName && check.Status != CheckStatus.Skip).ShouldAllBe(check => check.Threshold >= 100);
    }

    [Fact]
    public void GivenChainShareFarOutsideItsBinomialInterval_WhenVerified_ThenTheChainShareCheckFails()
    {
        // Arrange
        JsonObject learned = VerifierSamples.Sample;
        double share = (double)learned["chains"]!["requestToDispense"]!["share"]!;
        learned["chains"]!["requestToDispense"]!["share"] = share - 0.1;

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        VerificationCheck check = report.Checks.Single(c => c.Path == "$.chains.requestToDispense.share");
        check.Status.ShouldBe(CheckStatus.Fail);
        check.Measured!.Value.ShouldBeGreaterThan(check.Threshold!.Value);
        check.Note!.ShouldContain("trials");
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0.5, false)]
    [InlineData(2, false)]
    public void GivenARunWhosePlannedAdministrationsAreScaled_WhenVerified_ThenTheAdministrationsPerOrderCheckFailsUnlessTheyAreTheModels(double factor, bool passes)
    {
        // Arrange
        EffectiveModel model = OrdersModel();
        JsonArray scaled = [.. model.Model.Chains[ChainNames.RequestToAdministration].Children.Knots!.Select(knot => (JsonNode)Math.Max(1, knot * factor))];
        var children = new JsonObject { ["chains"] = new JsonObject { [ChainNames.RequestToAdministration] = new JsonObject { ["children"] = new JsonObject { ["knots"] = scaled } } } };
        (JsonObject learned, _) = VerifierSamples.LearnInProcess(VerifierSamples.Patched(model, children.ToJsonString()), model, 3_000, VerifierSamples.Seed);

        // Act
        VerificationCheck check = AdministrationsPerOrder(model, learned);

        // Assert
        check.Status.ShouldBe(passes ? CheckStatus.Pass : CheckStatus.Fail, check.ToString());
    }

    [Fact]
    public void GivenARunGivingEveryPlannedDose_WhenVerified_ThenTheAdministrationsPerOrderCheckFails()
    {
        // Arrange: as if the orders' frequencies and discharges cut no dose, each order's administrations follow the planned table.
        EffectiveModel model = OrdersModel();
        (JsonObject learned, _) = VerifierSamples.LearnInProcess(model, model, 1_000, VerifierSamples.Seed);
        learned["chains"]![ChainNames.RequestToAdministration]!["children"] = model.Merged["chains"]![ChainNames.RequestToAdministration]!["children"]!.DeepClone();

        // Act
        VerificationCheck check = AdministrationsPerOrder(model, learned);

        // Assert
        check.Status.ShouldBe(CheckStatus.Fail, check.ToString());
    }

    [Fact]
    public void GivenSample_WhenVerified_ThenEveryMeasuredStatisticRestsOnARecordedSupportCell()
    {
        // Arrange
        JsonObject learned = VerifierSamples.Sample;

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert: no allowance falls back to minPatientsPerCell.
        RecordedCells.Measured(report).Length.ShouldBeGreaterThan(100);
        RecordedCells.Missing(report, learned).ShouldBeEmpty();
    }

    [Fact]
    public void GivenALagOneFarFromAHighShareItemsModel_WhenVerifiedAtTheSampleSize_ThenTheCheckFails()
    {
        // Arrange: 787-2 has share 0.85 and lag 0.95 in the model; the sample's estimate is moved to 0.3. Lag-1 is learned
        // from within-patient demeaned pairs, free of the share, so its allowance does not grow with the share.
        JsonObject learned = VerifierSamples.Sample;
        learned["baselines"]!["787-2"]!["lag1"] = 0.3;

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        VerificationCheck check = report.Checks.Single(c => c.Path == "$.baselines.787-2.lag1");
        check.Status.ShouldBe(CheckStatus.Fail, check.ToString());
        VerificationThresholds thresholds = VerificationThresholds.Of(VerifierSamples.Model.Model);
        check.Threshold!.Value.ShouldBe(thresholds.Baselines + (thresholds.Z * 0.5 / Math.Sqrt(PatientsOf(learned, "$.baselines.787-2"))), 0.0001);
    }

    [Fact]
    public void GivenALagOneFarFromTheModel_WhenItRestsOnTooFewPatientsToFail_ThenTheCheckIsSkippedAsNotIdentifiable()
    {
        // Arrange: at 10 patients the allowance passes half the scale.
        JsonObject learned = VerifierSamples.Sample;
        learned["baselines"]!["787-2"]!["lag1"] = 0.3;
        learned["support"]!["baselines"]!["cells"]!["$.baselines.787-2"]!["patients"] = 10;

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        VerificationCheck check = report.Checks.Single(c => c.Path == "$.baselines.787-2.lag1");
        check.Status.ShouldBe(CheckStatus.Skip);
        check.Note.ShouldBe("skipped: not identifiable at this sample size");
    }

    [Fact]
    public void GivenATableRestingOnManyMorePatients_WhenVerified_ThenItsThresholdTightensTowardTheFloor()
    {
        // Arrange
        JsonObject learned = VerifierSamples.Sample;
        learned["support"]!["population"]!["cells"]!["$.population.birthYear"]!["patients"] = 1_000_000;

        // Act
        double sampled = ModelVerifier.Verify(VerifierSamples.Model, VerifierSamples.Sample).Checks.Single(c => c.Path == "$.population.birthYear").Threshold!.Value;
        double large = ModelVerifier.Verify(VerifierSamples.Model, learned).Checks.Single(c => c.Path == "$.population.birthYear").Threshold!.Value;

        // Assert: the floor plus the table's resolution (half a knot interval) and a sampling term of 0.0015.
        large.ShouldBeLessThan(sampled);
        large.ShouldBeLessThan(0.1);
    }

    [Fact]
    public void GivenTheShippedDefaultModel_WhenItsThresholdsAreRead_ThenEveryKindIsInTheModelAndEqualsTheCodeFallback()
    {
        // Arrange
        EffectiveModel model = ModelLoader.LoadDefault();

        // Act
        VerificationThresholds thresholds = VerificationThresholds.Of(model.Model);

        // Assert
        model.Model.Support["verification"].EnumerateObject().Select(kind => kind.Name).ShouldBe(thresholds.All().Select(kind => kind.Name), ignoreOrder: true);
        thresholds.ShouldBe(new VerificationThresholds());
    }

    [Fact]
    public void GivenVolumeGroupSuppressedInASampleWhoseBinsAreThin_WhenVerified_ThenItsCheckIsSkippedAsSuppressed()
    {
        // Arrange: a cell size the sample's thinnest LOS bin does not reach, under which the learner withholds the group.
        JsonObject learned = WithLabWithheld(VerifierSamples.DoubledLabs);
        learned["support"]!["minPatientsPerCell"] = VerifierSamples.Patients;

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        VerificationCheck check = report.Checks.Single(c => c.Path == "$.volumes.lab");
        check.Status.ShouldBe(CheckStatus.Skip);
        check.Note.ShouldBe("skipped: suppressed");
    }

    [Fact]
    public void GivenVolumeGroupSuppressedInASampleWithPatientsInEveryBin_WhenVerified_ThenItsCheckFails()
    {
        // Arrange: 200 patients hold far more than 10 in every LOS bin, so nothing but missing encounters withholds the group.
        JsonObject learned = WithLabWithheld(VerifierSamples.Sample);

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        report.Checks.Where(check => check.Status == CheckStatus.Fail).Select(check => check.Path).ShouldBe(["$.volumes.lab"]);
    }

    [Fact]
    public void GivenAGroupTheModelLacksSuppressedInTheSample_WhenVerified_ThenItsCheckFails()
    {
        // Arrange: the sample holds cultures, too few to learn, and the model draws none.
        EffectiveModel model = VerifierSamples.Patched(VerifierSamples.Model, """{ "volumes": { "microbiology": null } }""");
        JsonObject learned = VerifierSamples.Sample;
        learned["volumes"]!.AsObject().Remove("microbiology");
        learned["support"]!["volumes"]!["suppressedGroups"] = new JsonArray("microbiology");

        // Act
        VerificationCheck check = ModelVerifier.Verify(model, learned).Checks.Single(c => c.Path == "$.volumes.microbiology");

        // Assert
        check.Status.ShouldBe(CheckStatus.Fail, check.ToString());
        check.Note.ShouldBe("the model has no such group, but the sample has its events");
    }

    [Theory]
    [InlineData(ResourceKind.HospitalCondition, ResourceKind.EdCondition, "I10", "$.items.diagnosis")]
    [InlineData(ResourceKind.IcuChartObservation, ResourceKind.IcuChartObservation, "8867-4", "$.items.chart.8867-4.values")]
    [InlineData(ResourceKind.LabObservation, ResourceKind.LabObservation, "718-7", "$.items.lab.718-7.values")]
    public void GivenARunWithoutACommonCode_WhenVerified_ThenItsCheckFailsInsteadOfTakingItForSuppressed(ResourceKind kind, ResourceKind otherKind, string code, string path)
    {
        // Arrange: a sample that suppresses other cells, as every sample of this size does.
        JsonObject learned = VerifierSamples.LearnWithout(
            VerifierSamples.Model, VerifierSamples.Patients, (record, json) => (record == kind || record == otherKind) && json.IndexOf(Encoding.UTF8.GetBytes($"\"{code}\"")) >= 0);
        ((long)learned["support"]!["items"]!["suppressedCells"]!).ShouldBeGreaterThan(0);

        // Act
        VerificationCheck check = ModelVerifier.Verify(VerifierSamples.Model, learned).Checks.Single(c => c.Path == path);

        // Assert
        check.Status.ShouldBe(CheckStatus.Fail, check.ToString());
        check.Note.ShouldNotBeNull().ShouldContain(path == "$.items.diagnosis" ? code : "but the sample has fewer than the 10");
    }

    [Theory]
    [InlineData("161", "$.items.drug", "161")]
    [InlineData("74169", "$.items.compound", "piperacillin-tazobactam")]
    public void GivenARunWithoutACommonFormularyEntry_WhenVerified_ThenItFailsNamingTheEntryThoughCompoundPicksHideTheWeights(string code, string path, string name)
    {
        // Arrange: every order, dispense and administration of the entry is gone; its other compound picks are not.
        JsonObject learned = VerifierSamples.LearnWithout(VerifierSamples.Model, VerifierSamples.Patients, VerifierSamples.PicksOf(VerifierSamples.Model, code));
        ((long)learned["support"]!["items"]!["formulary"]!["compoundPicks"]!).ShouldBeGreaterThan(0);

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        VerificationCheck check = report.Checks.Where(check => check.Path == path).ShouldHaveSingleItem();
        check.Status.ShouldBe(CheckStatus.Fail, check.ToString());
        check.Note.ShouldNotBeNull().ShouldStartWith($"the model draws {name} in more patients");
    }

    [Fact]
    public void GivenARunWithoutADrugTheModelRarelyOrders_WhenVerified_ThenItsAbsenceIsNotFailed()
    {
        // Arrange: few patients of a small, thin run are expected to have norepinephrine.
        EffectiveModel model = VerifierSamples.Patched(VerifierSamples.Model, """{ "volumes": { "medication": { "density": 0.05 }, "icuMedication": { "density": 0.05 } } }""");
        JsonObject learned = VerifierSamples.LearnWithout(model, 60, VerifierSamples.PicksOf(model, "7512"));

        // Act
        VerificationReport report = ModelVerifier.Verify(model, learned);

        // Assert
        report.Checks.Where(check => check.Path is "$.items.drug" or "$.items.compound").ShouldAllBe(check => check.Status == CheckStatus.Skip);
    }

    [Theory]
    [InlineData("""{ }""")]
    [InlineData("""{ "volumes": { "medication": null } }""")]
    [InlineData("""{ "items": { "compound": { "piperacillin-tazobactam": { "code": null }, "dextrose-saline-potassium": { "code": null } } } }""")]
    [InlineData("""{ "volumes": { "medication": null }, "items": { "compound": { "piperacillin-tazobactam": { "code": null }, "dextrose-saline-potassium": { "code": null } } } }""")]
    [InlineData("""{ "volumes": { "medication": { "density": 0.05 }, "icuMedication": { "density": 0.05 }, "edMedication": { "density": 0.05 } } }""")]
    [InlineData("""{ "volumes": { "medication": { "density": 0.2 }, "icuMedication": { "density": 0.2 } }, "messiness": { "scale": 10 } }""")]
    [InlineData("""{ "volumes": { "maxResourcesPerPatient": 4000 } }""")]
    public void GivenCorrectRuns_WhenVerified_ThenNoFormularyCheckFailsAtAnySize(string patch)
    {
        // Arrange: compounds are written by reference, by their own code and, without one, by their text.
        EffectiveModel model = VerifierSamples.Patched(VerifierSamples.Model, patch);

        // Act
        VerificationCheck[] checks =
        [
            .. ((int[])[15, 40, 100, 200]).AsParallel()
                .SelectMany(patients => ModelVerifier.Verify(model, VerifierSamples.LearnInProcess(model, model, patients, (ulong)patients).Layer).Checks)
                .Where(check => check.Path is "$.items.drug" or "$.items.compound"),
        ];

        // Assert
        checks.Where(check => check.Status == CheckStatus.Fail).Select(check => check.ToString()).ShouldBeEmpty();
    }
    [Fact]
    public void GivenARunHoldingACodeOnTooFewPatientsToLearnIt_WhenVerified_ThenTheCheckOfItsCatalogPasses()
    {
        // Arrange: 200 patients test few cultures, so most antibiotics rest on fewer than 10 of them.
        JsonObject learned = VerifierSamples.Sample;
        learned["items"]!["antibiotic"].ShouldSatisfyAllConditions(
            catalog => (catalog?.AsObject().Count ?? 0).ShouldBeLessThan(VerifierSamples.Model.Model.Items.Antibiotic.Count));

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        report.Checks.Where(check => check.Path.StartsWith("$.items.antibiotic", StringComparison.Ordinal)).ShouldAllBe(check => check.Status != CheckStatus.Fail);
    }

    [Fact]
    public void GivenARunWhoseHeaviestPatientsTheCapCuts_WhenVerified_ThenItPassesAndTheCutKindsChecksSayWhyTheyAreSkipped()
    {
        // Arrange: the cap drops ICU outputs, charting and more of the patients above it, never a diagnosis.
        EffectiveModel model = VerifierSamples.Patched(VerifierSamples.Model, """{ "volumes": { "maxResourcesPerPatient": 4000 } }""");
        (JsonObject learned, long records) = VerifierSamples.LearnInProcess(model, model, VerifierSamples.Patients, VerifierSamples.Seed);
        records.ShouldBeLessThan(VerifierSamples.LearnInProcess(VerifierSamples.Model, model, VerifierSamples.Patients, VerifierSamples.Seed).Records);

        // Act
        VerificationReport report = ModelVerifier.Verify(model, learned);

        // Assert
        report.Checks.Where(check => check.Status == CheckStatus.Fail).ShouldBeEmpty(report.ToMarkdown());
        VerificationCheck[] cut = [.. report.Checks.Where(check => check.Note == "skipped: volumes.maxResourcesPerPatient cuts it")];
        cut.Select(check => check.Path).ShouldContain("$.volumes.output");
        cut.Select(check => check.Path).ShouldContain("$.volumes.chart");
        report.Checks.Single(check => check.Path == "$.volumes.diagnosis.counts.long").Status.ShouldBe(CheckStatus.Pass);
        report.Checks.Single(check => check.Path == "$.items.lab.718-7.values").Status.ShouldBe(CheckStatus.Pass);
    }

    [Fact]
    public void GivenARunBelowTheCap_WhenVerified_ThenNoCheckIsSkippedForIt()
    {
        // Arrange
        EffectiveModel model = VerifierSamples.Patched(VerifierSamples.Model, """{ "volumes": { "maxResourcesPerPatient": 10000000 } }""");

        // Act
        VerificationReport report = ModelVerifier.Verify(model, VerifierSamples.Sample);

        // Assert
        report.Checks.ShouldNotContain(check => check.Note != null && check.Note.Contains("maxResourcesPerPatient", StringComparison.Ordinal));
    }

    [Fact]
    public void GivenSparseRuns_WhenVerified_ThenNoBaselineCheckFailsAndUnidentifiableOnesSaySo()
    {
        // Arrange: few draws per stay leave an item's lag-1 resting on a handful of within-stay pairs, whatever its patients.
        EffectiveModel model = VerifierSamples.Patched(VerifierSamples.LabsOnly, """{ "volumes": { "lab": { "density": 0.05 } } }""");

        // Act
        VerificationCheck[] checks =
        [
            .. Enumerable.Range(100, 6).AsParallel()
                .SelectMany(seed => ModelVerifier.Verify(model, VerifierSamples.LearnInProcess(model, model, VerifierSamples.Patients, (ulong)seed).Layer).Checks)
                .Where(check => check.Name == VerificationThresholds.BaselinesName),
        ];

        // Assert
        checks.Where(check => check.Status == CheckStatus.Fail).Select(check => check.ToString()).ShouldBeEmpty();
        checks.Count(check => check.Status == CheckStatus.Pass && check.Path.EndsWith("lag1", StringComparison.Ordinal)).ShouldBeGreaterThan(50);
        checks.ShouldContain(check => check.Note == "skipped: not identifiable at this sample size");
    }

    [Fact]
    public void GivenAnItemInAnotherPanelToo_WhenVerified_ThenItsCorrelationIsExpectedAsTheOtherPanelsDrawsDiluteIt()
    {
        // Arrange: 2823-3 is drawn four times out of five in a panel of its own, which moves its chain and not 2160-0's.
        EffectiveModel model = VerifierSamples.Patched(VerifierSamples.LabsOnly, """
            {
              "panels": {
                "basic-metabolic": { "items": ["2823-3", "2160-0"], "weight": 1, "correlation": [[1, 0.9], [0.9, 1]] },
                "potassium": { "items": ["2823-3"], "weight": 4 },
                "blood-count": null, "magnesium-phosphate": null, "coagulation": null, "blood-gas": null, "hepatic-function": null, "lactate": null
              },
              "baselines": { "2823-3": { "betweenPatientShare": 0, "lag1": 0.9 }, "2160-0": { "betweenPatientShare": 0, "lag1": 0.9 } }
            }
            """);
        (JsonObject learned, _) = VerifierSamples.LearnInProcess(model, model, 600, VerifierSamples.Seed);
        ((double)learned["panels"]!["basic-metabolic"]!["correlation"]![0]![1]!).ShouldBeLessThan(0.7);

        // Act
        VerificationCheck check = ModelVerifier.Verify(model, learned).Checks.Single(c => c.Path == "$.panels.basic-metabolic.correlation");

        // Assert
        check.Status.ShouldBe(CheckStatus.Pass, check.ToString());
        check.Measured!.Value.ShouldBeLessThan(0.1);
    }

    [Fact]
    public void GivenARareGroupAbsentFromASampleTooSmallToShowIt_WhenVerified_ThenItsCountCheckIsSkippedNotFailed()
    {
        // Arrange: no culture in a sample of one encounter per LOS bin, which the model expects in about half an encounter.
        JsonObject learned = WithoutMicrobiology(VerifierSamples.Sample);
        learned["support"]!["volumes"]!["encounters"]!["hospitalStay"] = new JsonObject { ["short"] = 1, ["medium"] = 1, ["long"] = 1 };

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        VerificationCheck check = report.Checks.Single(c => c.Path == "$.volumes.microbiology");
        check.Status.ShouldBe(CheckStatus.Skip, check.ToString());
        check.Note.ShouldBe("skipped: too few patients to verify at this sample size");
    }

    [Fact]
    public void GivenARareGroupAbsentFromAThinSampleWhoseScopesGroupsWereWithheld_WhenVerified_ThenItsCountCheckIsSkippedNotFailed()
    {
        // Arrange: a sample too thin for any hospital-stay group, as a three-patient run is under the default cell size:
        // its groups withheld and one stay in each bin.
        JsonObject learned = WithHospitalStayGroupsWithheld(WithoutMicrobiology(VerifierSamples.Sample));
        learned["support"]!["volumes"]!["encounters"]!["hospitalStay"] = new JsonObject { ["short"] = 1, ["medium"] = 1, ["long"] = 1 };

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        VerificationCheck check = report.Checks.Single(c => c.Path == "$.volumes.microbiology");
        check.Status.ShouldBe(CheckStatus.Skip, check.ToString());
        check.Note.ShouldBe("skipped: too few patients to verify at this sample size");
    }

    [Fact]
    public void GivenARareGroupAbsentFromAWellSupportedSampleWhoseScopesGroupsWereWithheld_WhenVerified_ThenItsCountCheckFails()
    {
        // Arrange: every other hospital-stay group withheld (as a stricter cell size would), but the sample's hundreds of
        // stays still counted per bin, so the missing cultures are judged against them.
        JsonObject learned = WithHospitalStayGroupsWithheld(WithoutMicrobiology(VerifierSamples.Sample));

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        VerificationCheck check = report.Checks.Single(c => c.Path == "$.volumes.microbiology");
        check.Status.ShouldBe(CheckStatus.Fail, check.ToString());
        check.Note.ShouldNotBeNull().ShouldContain("encounters, but the sample has none");
    }

    [Fact]
    public void GivenARareGroupAbsentFromAWellSupportedSample_WhenVerified_ThenItsCountCheckFails()
    {
        // Arrange: no culture among the hundreds of hospital stays of the sample.
        JsonObject learned = WithoutMicrobiology(VerifierSamples.Sample);

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        VerificationCheck check = report.Checks.Single(c => c.Path == "$.volumes.microbiology");
        check.Status.ShouldBe(CheckStatus.Fail, check.ToString());
        check.Note.ShouldNotBeNull().ShouldContain("encounters, but the sample has none");
        report.Passed.ShouldBeFalse();
    }

    [Fact]
    public void GivenALabItemInNoPanel_WhenVerified_ThenItsValuesAndBaselineAreSkippedAsNeverDrawn()
    {
        // Arrange: a model whose lab catalog holds an item no panel lists, as one learned over another model's catalog
        // can; the engine never draws it, so the sample has none of it.
        const string Code = "unpaneled-1";
        JsonNode item = VerifierSamples.Model.Merged["items"]!["lab"]!["718-7"]!.DeepClone();
        var patch = new JsonObject
        {
            ["items"] = new JsonObject { ["lab"] = new JsonObject { [Code] = item } },
            ["baselines"] = new JsonObject { [Code] = new JsonObject { ["betweenPatientShare"] = 0.5, ["lag1"] = 0.5 } },
        };
        EffectiveModel model = VerifierSamples.Patched(VerifierSamples.Model, patch.ToJsonString());

        // Act
        VerificationReport report = ModelVerifier.Verify(model, VerifierSamples.Sample);

        // Assert
        foreach (string path in (string[])[$"$.items.lab.{Code}.values", $"$.baselines.{Code}"])
        {
            VerificationCheck check = report.Checks.Single(c => c.Path == path);
            check.Status.ShouldBe(CheckStatus.Skip, path);
            check.Note.ShouldBe("skipped: in no panel, so the engine never draws it", path);
        }

        report.Passed.ShouldBeTrue(report.ToMarkdown());
    }

    [Fact]
    public void GivenASampleWhoseWellSupportedDiagnosisCatalogHoldsOnlyACodeTheModelLacks_WhenLearnedAndVerified_ThenTheDiagnosisCheckFails()
    {
        // Arrange: generate from the sample model with its diagnosis catalog replaced by one code the expected model lacks,
        // so every patient's diagnoses carry that code and the learner keeps it as a well-supported cell.
        const string Code = "Z99.89";
        var diagnosis = new JsonObject();
        foreach ((string code, _) in VerifierSamples.Model.Merged["items"]!["diagnosis"]!.AsObject())
        {
            diagnosis[code] = null;
        }

        diagnosis[Code] = VerifierSamples.Model.Merged["items"]!["diagnosis"]!["I10"]!.DeepClone();
        EffectiveModel generating = VerifierSamples.Patched(
            VerifierSamples.Model, new JsonObject { ["items"] = new JsonObject { ["diagnosis"] = diagnosis } }.ToJsonString());
        (JsonObject learned, _) = VerifierSamples.LearnInProcess(generating, VerifierSamples.Model, VerifierSamples.Patients, VerifierSamples.Seed);
        learned["items"]!["diagnosis"]!.AsObject().Select(entry => entry.Key).ShouldBe([Code]);

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        VerificationCheck check = report.Checks.Single(c => c.Path == "$.items.diagnosis");
        check.Status.ShouldBe(CheckStatus.Fail, check.ToString());
        check.Note.ShouldBe("the sample draws only codes the model does not weight");
    }

    [Fact]
    public void GivenATenPickSampleWithoutSuppressionWhoseDiagnosesShareNoCodeWithTheModel_WhenVerified_ThenTheDiagnosisCheckFails()
    {
        // Arrange: no cell suppressed, so every model code stays in the comparison, and only 10 patients and 10 picks, so
        // the sampling tolerance alone would reach half the scale and skip the check as uninformative.
        JsonObject learned = VerifierSamples.Sample;
        JsonObject diagnosis = learned["items"]!["diagnosis"]!.AsObject();
        JsonNode entry = diagnosis.First().Value!.DeepClone();
        learned["items"]!["diagnosis"] = new JsonObject { ["Z99.89"] = entry.DeepClone(), ["Z99.81"] = entry.DeepClone() };
        JsonObject support = learned["support"]!["items"]!.AsObject();
        support[SectionSupport.SuppressedCellsProperty] = 0;
        support[CellSupport.Property]!["$.items.diagnosis"] = new JsonObject { [CellSupport.PatientsProperty] = 10, [CellSupport.RecordsProperty] = 10 };
        learned["support"]!["minPatientsPerCell"] = 10;

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        VerificationCheck check = report.Checks.Single(c => c.Path == "$.items.diagnosis");
        check.Status.ShouldBe(CheckStatus.Fail, check.ToString());
        check.Note.ShouldBe("the sample draws only codes the model does not weight");
    }

    [Fact]
    public void GivenAnUnresolvedReferenceInTheSample_WhenVerified_ThenTheIntegrityCensusFailsForItsPath()
    {
        // Arrange
        JsonObject learned = VerifierSamples.Sample;
        JsonNode specimen = learned["support"]!["references"]!["Observation.specimen"]!;
        specimen["resolved"] = (long)specimen["total"]! - 1;

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        report.Checks.Where(check => check.Status == CheckStatus.Fail).Select(check => check.Path).ShouldBe(["Observation.specimen"]);
    }

    [Fact]
    public void GivenRecordsOfNoKnownKind_WhenVerified_ThenTheClosedCatalogueCheckFailsNamingTheirResourceType()
    {
        // Arrange
        JsonObject learned = VerifierSamples.Sample;
        learned["support"]!["unresolvedRecords"] = 3;
        learned["support"]!["unresolvedRecordsByResourceType"] = new JsonObject { ["Basic"] = 3 };

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        VerificationCheck check = report.Checks.Single(c => c.Name == VerificationThresholds.UnclassifiedRecordsName);
        check.Status.ShouldBe(CheckStatus.Fail);
        check.Measured.ShouldBe(3);
        check.Note!.ShouldContain("Basic");
    }

    [Fact]
    public void GivenUnknownThresholdInTheModel_WhenVerified_ThenModelValidationExceptionNamesItsPath()
    {
        // Arrange
        EffectiveModel model = VerifierSamples.Patched(VerifierSamples.Model, """{"support":{"verification":{"kz":0.2,"counts":-1}}}""");

        // Act
        var exception = Should.Throw<ModelValidationException>(() => ModelVerifier.Verify(model, VerifierSamples.Sample));

        // Assert
        exception.Errors.Select(error => error.JsonPath).ShouldBe(["$.support.verification.counts", "$.support.verification.kz"], ignoreOrder: true);
    }

    [Fact]
    public void GivenModelWithoutFaultRates_WhenTheMessySampleIsVerified_ThenTheObservedFaultsFailTheirRateChecks()
    {
        // Arrange: a model that expects a clean sample.
        EffectiveModel model = VerifierSamples.Patched(VerifierSamples.Model, """{ "messiness": { "faults": null } }""");

        // Act
        VerificationReport report = ModelVerifier.Verify(model, VerifierSamples.Sample);

        // Assert
        VerificationCheck[] failed = [.. report.Checks.Where(check => check.Status == CheckStatus.Fail)];
        failed.ShouldAllBe(check => check.Name == VerificationThresholds.FaultRatesName);
        failed.Select(check => check.Path).ShouldContain("$.messiness.faults.MissingUnit.IcuChartObservation");
        failed.Select(check => check.Path).ShouldContain("$.messiness.faults.DroppedOptionalLink.HospitalEncounter");
    }

    [Fact]
    public void GivenModelWithFaultRates_WhenItsMessySampleIsVerified_ThenEveryFaultRateIsCheckedAndNoneFails()
    {
        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, VerifierSamples.Sample);

        // Assert: one check per catalogued fault and kind, measured wherever the sample has the kind.
        VerificationCheck[] rates = [.. report.Checks.Where(check => check.Name == VerificationThresholds.FaultRatesName)];
        rates.Length.ShouldBe(FaultCatalogue.All.Sum(fault => fault.AppliesTo.Count));
        rates.ShouldNotContain(check => check.Status == CheckStatus.Fail);
        rates.Count(check => check.Status == CheckStatus.Pass).ShouldBeGreaterThan(30);
        report.Checks.Single(check => check.Name == VerificationThresholds.UnclassifiedFaultsName).Status.ShouldBe(CheckStatus.Pass);
        report.Passed.ShouldBeTrue(report.ToMarkdown());
    }

    [Fact]
    public void GivenALearnedFaultRateOutsideItsBinomialInterval_WhenVerified_ThenItsCheckFails()
    {
        // Arrange: the chart's missing-unit rate (0.14 in the model) learned 0.03 higher, many standard errors over its trials.
        JsonObject learned = VerifierSamples.Sample;
        JsonNode faults = learned["messiness"]!["faults"]!["MissingUnit"]!;
        faults["IcuChartObservation"] = (double)faults["IcuChartObservation"]! + 0.03;

        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, learned);

        // Assert
        VerificationCheck check = report.Checks.Single(c => c.Path == "$.messiness.faults.MissingUnit.IcuChartObservation");
        check.Status.ShouldBe(CheckStatus.Fail);
        check.Note!.ShouldContain("trials");
        report.Checks.Where(c => c.Status == CheckStatus.Fail).ShouldHaveSingleItem();
    }

    [Fact]
    public void GivenOnlyWarnings_WhenReported_ThenTheReportPassesAndCountsThem()
    {
        // Arrange
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, VerifierSamples.Sample)
            .With([VerificationCheck.Warned(VerificationThresholds.UnclassifiedFaultsName, "$.support.messiness.unclassified['X.status']", 2, "note")]);

        // Act
        string json = report.ToJson();

        // Assert
        report.Passed.ShouldBeTrue();
        report.Count(CheckStatus.Warn).ShouldBe(1);
        JsonNode.Parse(json)!["summary"]!["warned"]!.GetValue<int>().ShouldBe(1);
        json.ShouldContain("\"status\": \"warn\"");
        report.ToMarkdown().ShouldContain("## Warnings");
    }

    [Fact]
    public void GivenTheSameInputs_WhenVerifiedTwice_ThenJsonAndMarkdownAreIdentical()
    {
        // Act
        VerificationReport first = ModelVerifier.Verify(VerifierSamples.Model, VerifierSamples.DoubledLabs);
        VerificationReport second = ModelVerifier.Verify(VerifierSamples.Model, VerifierSamples.DoubledLabs);

        // Assert
        second.ToJson().ShouldBe(first.ToJson());
        second.ToMarkdown().ShouldBe(first.ToMarkdown());
    }

    [Fact]
    public void GivenAFailingReport_WhenRenderedAsMarkdown_ThenEveryCheckIsListedWithItsStatus()
    {
        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, VerifierSamples.DoubledLabs);
        string markdown = report.ToMarkdown();

        // Assert
        markdown.ShouldContain("**FAIL**");
        foreach (VerificationCheck check in report.Checks)
        {
            string status = check.Status switch { CheckStatus.Pass => "pass", CheckStatus.Fail => "FAIL", _ => "skip" };
            markdown.ShouldContain($"| {status} | {check.Name} | `{check.Path}` |");
        }
    }

    [Fact]
    public void GivenAFailingReport_WhenRenderedAsJson_ThenItCarriesTheResultCountsAndEveryCheck()
    {
        // Act
        VerificationReport report = ModelVerifier.Verify(VerifierSamples.Model, VerifierSamples.DoubledLabs);
        JsonNode json = JsonNode.Parse(report.ToJson())!;

        // Assert
        ((bool)json["passed"]!).ShouldBeFalse();
        ((string)json["modelHash"]!).ShouldBe(VerifierSamples.Model.Hash);
        json["checks"]!.AsArray().Count.ShouldBe(report.Checks.Count);
        ((int)json["summary"]!["failed"]!).ShouldBe(report.Checks.Count(check => check.Status == CheckStatus.Fail));
        json["checks"]![0]!.AsObject().Select(property => property.Key).ShouldBe(["name", "path", "status", "measured", "threshold", "note"]);
    }

    private static JsonObject WithLabWithheld(JsonObject learned)
    {
        learned["volumes"]!.AsObject().Remove("lab");
        learned["support"]!["volumes"]!["suppressedGroups"] = new JsonArray("lab");
        learned["support"]!["volumes"]!["suppressedCells"] = 3;
        return learned;
    }

    private static double PatientsOf(JsonObject learned, string cell) => learned["support"]!["baselines"]!["cells"]![cell]!["patients"]!.Deserialize<double>();

    // The layer as the learner writes it when every hospital-stay group but microbiology is too thin: none is learned, each
    // is listed as suppressed and no cell support is recorded for them.
    private static JsonObject WithHospitalStayGroupsWithheld(JsonObject learned)
    {
        string[] thin = ["lab", "diagnosis", "procedure", "medication"];
        foreach (string group in thin)
        {
            learned["volumes"]!.AsObject().Remove(group);
        }

        learned["support"]!["volumes"]!["cells"] = new JsonObject();
        learned["support"]!["volumes"]!["suppressedGroups"] = new JsonArray([.. thin.Select(group => (JsonNode)group)]);
        return learned;
    }

    // The layer as the learner writes it when the sample holds no culture: the group is not learned and listed as such.
    // The default model with only its medication orders and their chains, thinned.
    private static EffectiveModel OrdersModel()
    {
        EffectiveModel model = ModelLoader.LoadDefault();
        var volumes = new JsonObject(model.Merged["volumes"]!.AsObject().Where(group => group.Key != "medication").Select(group => KeyValuePair.Create(group.Key, (JsonNode?)null)))
        {
            ["medication"] = new JsonObject { ["density"] = 0.3 },
        };
        return VerifierSamples.Patched(model, new JsonObject { ["volumes"] = volumes }.ToJsonString());
    }

    private static VerificationCheck AdministrationsPerOrder(EffectiveModel model, JsonObject learned) =>
        ModelVerifier.Verify(model, learned).Checks.Single(check => check.Path == "$.chains.requestToAdministration.children");

    private static JsonObject WithoutMicrobiology(JsonObject learned)
    {
        learned["volumes"]!.AsObject().Remove("microbiology");
        learned["support"]!["volumes"]!["groupsWithoutRecords"] = new JsonArray("microbiology");
        return learned;
    }
}
