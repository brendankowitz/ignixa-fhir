// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

/// <summary>
/// Validation of what the fidelity tiers read: the tier names, <c>baselines</c> and panel correlation matrices.
/// </summary>
public class FidelityTierValidationTests
{
    [Theory]
    [InlineData("independent", "baseline")]
    [InlineData("baseline", "correlated")]
    [InlineData("correlated", "independent")]
    public void GivenSupportedTiers_WhenLoaded_ThenModelCarriesThem(string labs, string charting)
    {
        // Act
        EffectiveModel model = LoadOverDefault("{\"fidelity\":{\"labs\":\"" + labs + "\",\"charting\":\"" + charting + "\"}}");

        // Assert
        model.Model.Fidelity.ShouldBe(new FidelitySection { Labs = labs, Charting = charting });
    }

    [Theory]
    [InlineData("labs")]
    [InlineData("charting")]
    public void GivenUnknownTier_WhenLoaded_ThenErrorAtItsTier(string provider) =>
        LoadOverDefaultErrors("{\"fidelity\":{\"" + provider + "\":\"Correlated\"}}").Select(e => e.JsonPath).ShouldBe([$"$.fidelity.{provider}"]);

    [Fact]
    public void GivenDefaultModel_WhenLoaded_ThenTiersCorrelatedWithAuthoredBaselinesAndCorrelations()
    {
        // Act
        CohortModel model = ModelLoader.LoadDefault().Model;

        // Assert
        model.Fidelity.ShouldBe(new FidelitySection { Labs = "correlated", Charting = "correlated" });
        model.Baselines.ShouldNotBeEmpty();
        model.Panels["blood-count"].Correlation.ShouldNotBeNull();
    }

    [Fact]
    public void GivenNonPositiveDefiniteCorrelation_WhenLoaded_ThenErrorAtTheMatrix()
    {
        // Arrange: every entry is valid, but three items cannot all correlate -0.9 with each other.
        const string Patch = """
            {"panels":{"coagulation":{"correlation":[[1,-0.9,-0.9],[-0.9,1,-0.9],[-0.9,-0.9,1]]}}}
            """;

        // Act
        IReadOnlyList<ModelError> errors = LoadOverDefaultErrors(Patch);

        // Assert
        errors.Select(e => e.JsonPath).ShouldBe(["$.panels.coagulation.correlation"]);
        errors[0].Message.ShouldContain("positive definite");
    }

    [Theory]
    [InlineData("[[1,0.5,0],[0.5,1,0],[0,0,1]]", "$.panels.magnesium-phosphate.correlation")]
    [InlineData("[[1,0.5],[0.5]]", "$.panels.magnesium-phosphate.correlation[1]")]
    [InlineData("[[1,0.5],null]", "$.panels.magnesium-phosphate.correlation[1]")]
    [InlineData("[[1,0.5],[0.4,1]]", "$.panels.magnesium-phosphate.correlation[1][0]")]
    [InlineData("[[0.9,0.5],[0.5,1]]", "$.panels.magnesium-phosphate.correlation[0][0]")]
    [InlineData("[[1,1.5],[0.5,1]]", "$.panels.magnesium-phosphate.correlation[0][1]")]
    [InlineData("[[1,1],[1,1]]", "$.panels.magnesium-phosphate.correlation")]
    public void GivenMalformedCorrelation_WhenLoaded_ThenErrorAtTheOffendingElement(string matrix, string path) =>
        LoadOverDefaultErrors("{\"panels\":{\"magnesium-phosphate\":{\"correlation\":" + matrix + "}}}").Select(e => e.JsonPath).ShouldContain(path);

    [Fact]
    public void GivenItemInTwoCorrelatedPanels_WhenLoaded_ThenErrorAtTheSecondListing()
    {
        // Arrange: a panel's correlation also correlates its items' baselines, so each item may have only one.
        const string Patch = """{"panels":{"z-panel":{"items":["2951-2","718-7"],"correlation":[[1,0.2],[0.2,1]]}}}""";

        // Act / Assert
        LoadOverDefaultErrors(Patch).Select(e => e.JsonPath).ShouldBe(["$.panels.z-panel.items[0]", "$.panels.z-panel.items[1]"]);
    }

    [Fact]
    public void GivenItemInCorrelatedAndUncorrelatedPanels_WhenLoaded_ThenValid() =>
        LoadOverDefault("""{"panels":{"z-panel":{"items":["2951-2","718-7"]}}}""").Model.Panels["z-panel"].Correlation.ShouldBeNull();

    [Theory]
    [InlineData("-0.1")]
    [InlineData("1")]
    [InlineData("1.5")]
    public void GivenBetweenPatientShareOutsideZeroToOne_WhenLoaded_ThenErrorAtTheShare(string share) =>
        LoadOverDefaultErrors("{\"baselines\":{\"718-7\":{\"betweenPatientShare\":" + share + ",\"lag1\":0}}}").Select(e => e.JsonPath)
            .ShouldBe(["$.baselines.718-7.betweenPatientShare"]);

    [Theory]
    [InlineData("-1")]
    [InlineData("1")]
    public void GivenLag1OutsideOpenUnitInterval_WhenLoaded_ThenErrorAtLag1(string lag1) =>
        LoadOverDefaultErrors("{\"baselines\":{\"718-7\":{\"betweenPatientShare\":0,\"lag1\":" + lag1 + "}}}").Select(e => e.JsonPath)
            .ShouldBe(["$.baselines.718-7.lag1"]);

    [Fact]
    public void GivenBaselineWithOnlyAShare_WhenLoaded_ThenLag1DefaultsToZero() =>
        LoadOverDefault("""{"baselines":{"75636-1":{"betweenPatientShare":0.4}}}""").Model.Baselines["75636-1"]
            .ShouldBe(new BaselineSpec { BetweenPatientShare = 0.4, Lag1 = 0 });

    [Fact]
    public void GivenBaselineForUnknownCode_WhenLoaded_ThenErrorAtTheEntry() =>
        LoadOverDefaultErrors("""{"baselines":{"0000-0":{"betweenPatientShare":0.4}}}""").Select(e => e.JsonPath).ShouldBe(["$.baselines.0000-0"]);

    private static EffectiveModel LoadOverDefault(string patch) =>
        ModelLoader.Load([new ModelLayer("default", ModelLoader.LoadDefault().Merged), ModelLoader.ReadLayer("patch", Encoding.UTF8.GetBytes(patch))]);

    private static IReadOnlyList<ModelError> LoadOverDefaultErrors(string patch) =>
        Should.Throw<ModelValidationException>(() => LoadOverDefault(patch)).Errors;
}
