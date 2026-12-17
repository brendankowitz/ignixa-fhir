// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

public class ModelLoaderTests
{
    // The slice-one lab and chart items; later tasks add to the catalogs without removing these.
    private static readonly string[] SliceOneLabCodes = ["2160-0", "2345-7", "2524-7", "2823-3", "2951-2", "4544-3", "718-7"];
    private static readonly string[] SliceOneChartCodes = ["59408-5", "8310-5", "8462-4", "8480-6", "8867-4", "9279-1"];

    [Fact]
    public void GivenNegativeDensity_WhenLoaded_ThenErrorAtPath() =>
        LoadErrors("""{"modelVersion":1,"volumes":{"chart":{"density":-1}}}""").ShouldContain(e => e.JsonPath == "$.volumes.chart.density");

    [Fact]
    public void GivenUnknownSection_WhenLoaded_ThenError() =>
        LoadErrors("""{"modelVersion":1,"bogus":{}}""").ShouldContain(e => e.JsonPath == "$.bogus");

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"modelVersion":99}""")]
    public void GivenMissingOrUnsupportedVersion_WhenLoaded_ThenError(string json) =>
        LoadErrors(json).ShouldContain(e => e.JsonPath == "$.modelVersion");

    [Fact]
    public void GivenFutureVersionWithUnknownMembers_WhenLoaded_ThenOnlyVersionErrorReported()
    {
        // Act
        IReadOnlyList<ModelError> errors = LoadErrors("""{"modelVersion":2,"bogus":{}}""");

        // Assert
        errors.Select(e => e.JsonPath).ShouldBe(["$.modelVersion"]);
        errors[0].Message.ShouldContain("not supported");
    }

    [Theory]
    [InlineData("""{"modelVersion":0}""", "modelVersion 0 is not supported")]
    [InlineData("""{"modelVersion":-1}""", "modelVersion -1 is not supported")]
    [InlineData("""{"modelVersion":1.0}""", "modelVersion 1.0 is not supported")]
    [InlineData("""{"modelVersion":"1"}""", "modelVersion \"1\" is not supported")]
    [InlineData("""{"modelVersion":{"major":1}}""", "is not supported")]
    [InlineData("""{}""", "modelVersion is required")]
    public void GivenVersionNotTheIntegerOne_WhenLoaded_ThenSingleVersionErrorWithReason(string json, string reason)
    {
        // Act
        IReadOnlyList<ModelError> errors = LoadErrors(json);

        // Assert
        errors.Count.ShouldBe(1);
        errors[0].JsonPath.ShouldBe("$.modelVersion");
        errors[0].Message.ShouldContain(reason);
    }

    [Fact]
    public void GivenDefaultModel_WhenLoaded_ThenValidAndFlavorAcuteCare() =>
        ModelLoader.LoadDefault().Model.Flavor.ShouldBe(CohortInfo.FlavorName);

    [Fact]
    public void GivenDefaultModel_WhenLoaded_ThenHashIsHashOfMergedJson()
    {
        // Act
        EffectiveModel model = ModelLoader.LoadDefault();

        // Assert
        model.Hash.ShouldMatch("^[0-9a-f]{32}$");
        model.Hash.ShouldBe(ModelHasher.Hash(model.Merged));
        ModelLoader.LoadDefault().Hash.ShouldBe(model.Hash);
    }

    [Fact]
    public void GivenDefaultModel_WhenLoaded_ThenSliceOneSectionsAuthored()
    {
        // Act
        CohortModel model = ModelLoader.LoadDefault().Model;

        // Assert
        SliceOneLabCodes.ShouldBeSubsetOf(model.Items.Lab.Keys);
        SliceOneChartCodes.ShouldBeSubsetOf(model.Items.Chart.Keys);
        model.Volumes.Lab.ShouldNotBeNull().Counts.Keys.ShouldBe(model.Topology.LosBins.Keys, ignoreOrder: true);
        model.Volumes.Chart.ShouldNotBeNull().Density.ShouldBe(1.0);
        model.Panels.ShouldNotBeEmpty();
        model.Topology.PatientsPerFacility.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenDefaultModel_WhenCanonicalsRead_ThenAllNeutral() =>
        ModelLoader.LoadDefault().Model.Canonicals.Values
            .ShouldAllBe(url => url.StartsWith("http://ignixa.dev/", StringComparison.Ordinal) || url.StartsWith("http://example.org/", StringComparison.Ordinal));

    [Fact]
    public void GivenOverlay_WhenLoaded_ThenLastLayerWinsAndHashChanges()
    {
        // Act
        EffectiveModel baseModel = ModelLoader.LoadDefault();
        EffectiveModel patched = LoadOverDefault("""{"volumes":{"chart":{"density":0.1}}}""");

        // Assert
        patched.Model.Volumes.Chart!.Density.ShouldBe(0.1);
        JsonNode.DeepEquals(patched.Merged["volumes"]!["lab"], baseModel.Merged["volumes"]!["lab"]).ShouldBeTrue();
        patched.Hash.ShouldNotBe(baseModel.Hash);
    }

    [Fact]
    public void GivenOverlayRestatingDefaultsInOtherSpelling_WhenLoaded_ThenHashUnchanged() =>
        LoadOverDefault("""{"flavor":"acute-care","population":{"deceasedShare":1E-1},"topology":{"edShare":0.60}}""").Hash.ShouldBe(ModelLoader.LoadDefault().Hash);

    [Fact]
    public void GivenFractionalModelVersion_WhenLoaded_ThenErrorAtModelVersion() =>
        LoadOverDefaultErrors("""{"modelVersion":1.5}""").Select(e => e.JsonPath).ShouldBe(["$.modelVersion"]);

    [Fact]
    public void GivenInvalidKnotsInItem_WhenLoaded_ThenErrorAtFullPath() =>
        LoadOverDefaultErrors("""{"items":{"lab":{"718-7":{"values":{"knots":[1,3,2]}}}}}""")
            .ShouldContain(e => e.JsonPath == "$.items.lab.718-7.values.knots[2]");

    [Fact]
    public void GivenFieldForeignToFamily_WhenLoaded_ThenErrorAtField() =>
        LoadOverDefaultErrors("""{"timeline":{"edToAdmissionHours":{"family":"const","value":2}}}""")
            .Select(e => e.JsonPath).ShouldBe(["$.timeline.edToAdmissionHours.knots"]);

    [Fact]
    public void GivenFieldForeignToNestedMixtureComponent_WhenLoaded_ThenErrorAtNestedField() =>
        LoadOverDefaultErrors("""{"topology":{"losDays":{"family":"mixture","knots":null,"components":[{"weight":1,"distribution":{"family":"const","value":3,"weights":{"a":1}}}]}}}""")
            .Select(e => e.JsonPath).ShouldBe(["$.topology.losDays.components[0].distribution.weights"]);

    [Fact]
    public void GivenDistributionBelowMinimum_WhenLoaded_ThenErrorAtDistribution() =>
        LoadOverDefaultErrors("""{"topology":{"staysPerPatient":{"knots":[0,1,2]}}}""")
            .Select(e => e.JsonPath).ShouldBe(["$.topology.staysPerPatient"]);

    [Fact]
    public void GivenSeveralProblems_WhenLoaded_ThenAllReportedTogether() =>
        LoadOverDefaultErrors("""{"volumes":{"lab":{"density":-1}},"population":{"deceasedShare":2},"fidelity":{"labs":"psychic"}}""")
            .Select(e => e.JsonPath).ShouldBe(["$.population.deceasedShare", "$.volumes.lab.density", "$.fidelity.labs"], ignoreOrder: true);

    [Theory]
    [InlineData("""{"topology":{"losBins":{"long":{"upperDays":30}}}}""")]
    [InlineData("""{"topology":{"losBins":{"extra":{}}}}""")]
    [InlineData("""{"topology":{"losBins":{"medium":{"upperDays":2}}}}""")]
    public void GivenLosBinsWithoutExactlyOneOpenBinOrWithRepeatedBounds_WhenLoaded_ThenErrorAtLosBins(string patch) =>
        LoadOverDefaultErrors(patch).ShouldContain(e => e.JsonPath == "$.topology.losBins");

    [Fact]
    public void GivenNonPositiveLosBinBound_WhenLoaded_ThenErrorAtBound() =>
        LoadOverDefaultErrors("""{"topology":{"losBins":{"short":{"upperDays":0}}}}""").ShouldContain(e => e.JsonPath == "$.topology.losBins.short.upperDays");

    [Fact]
    public void GivenCountsForUnknownBin_WhenLoaded_ThenErrorAtThatBin() =>
        LoadOverDefaultErrors("""{"volumes":{"lab":{"counts":{"bogus":{"family":"const","value":1}}}}}""")
            .Select(e => e.JsonPath).ShouldBe(["$.volumes.lab.counts.bogus"]);

    [Fact]
    public void GivenCountsMissingABin_WhenLoaded_ThenErrorAtCounts() =>
        LoadOverDefaultErrors("""{"volumes":{"lab":{"counts":{"long":null}}}}""").Select(e => e.JsonPath).ShouldBe(["$.volumes.lab.counts"]);

    [Fact]
    public void GivenPanelReferencingUnknownLab_WhenLoaded_ThenErrorAtPanelItem() =>
        LoadOverDefaultErrors("""{"panels":{"odd":{"items":["718-7","0000-0"]}}}""").Select(e => e.JsonPath).ShouldBe(["$.panels.odd.items[1]"]);

    [Fact]
    public void GivenPanelWithoutWeight_WhenLoaded_ThenWeightDefaultsToOne() =>
        LoadOverDefault("""{"panels":{"odd":{"items":["718-7"]}}}""").Model.Panels["odd"].Weight.ShouldBe(1.0);

    [Fact]
    public void GivenNegativePanelWeight_WhenLoaded_ThenErrorAtWeight() =>
        LoadOverDefaultErrors("""{"panels":{"lactate":{"weight":-1}}}""").Select(e => e.JsonPath).ShouldBe(["$.panels.lactate.weight"]);

    [Fact]
    public void GivenLabVolumesWithoutPositivelyWeightedPanel_WhenLoaded_ThenErrorAtPanels() =>
        LoadOverDefaultErrors(PanelsPatch("{\"weight\":0}"))
            .Select(e => e.JsonPath).ShouldBe(["$.panels"]);

    [Fact]
    public void GivenNoLabVolumesAndNoPanels_WhenLoaded_ThenValid() =>
        LoadOverDefault("""{"volumes":{"lab":null},"panels":null}""").Model.Panels.ShouldBeEmpty();

    [Fact]
    public void GivenUnsupportedGender_WhenLoaded_ThenErrorAtWeight() =>
        LoadOverDefaultErrors("""{"population":{"gender":{"weights":{"robot":1}}}}""").Select(e => e.JsonPath).ShouldBe(["$.population.gender.weights.robot"]);

    [Fact]
    public void GivenWrongValueType_WhenLoaded_ThenErrorAtPathWithoutLineNumbers()
    {
        // Act
        IReadOnlyList<ModelError> errors = LoadOverDefaultErrors("""{"topology":{"edShare":"most"}}""");

        // Assert
        errors.Count.ShouldBe(1);
        errors[0].JsonPath.ShouldBe("$.topology.edShare");
        errors[0].Message.ShouldNotContain("LineNumber");
    }

    [Fact]
    public void GivenUnknownNestedField_WhenLoaded_ThenErrorAtField() =>
        LoadOverDefaultErrors("""{"items":{"lab":{"718-7":{"colour":"red"}}}}""").Select(e => e.JsonPath).ShouldBe(["$.items.lab.718-7.colour"]);

    [Fact]
    public void GivenRequiredScalarRemoved_WhenLoaded_ThenErrorAtSection() =>
        LoadOverDefaultErrors("""{"topology":{"icuShare":null}}""").ShouldContain(e => e.JsonPath == "$.topology" && e.Message.Contains("icuShare"));

    [Fact]
    public void GivenRequiredSectionRemoved_WhenLoaded_ThenErrorAtSection() =>
        LoadOverDefaultErrors("""{"timeline":null}""").Select(e => e.JsonPath).ShouldBe(["$.timeline"]);

    [Fact]
    public void GivenOtherFlavor_WhenLoaded_ThenErrorAtFlavor() =>
        LoadOverDefaultErrors("""{"flavor":"outpatient"}""").Select(e => e.JsonPath).ShouldBe(["$.flavor"]);

    [Fact]
    public void GivenRelativeCanonical_WhenLoaded_ThenErrorAtCanonical() =>
        LoadOverDefaultErrors("""{"canonicals":{"mine":"/relative/path"}}""").Select(e => e.JsonPath).ShouldBe(["$.canonicals.mine"]);

    [Fact]
    public void GivenFaultRates_WhenLoaded_ThenUnknownFaultError() =>
        LoadOverDefaultErrors("""{"messiness":{"faults":{"typo":{"LabObservation":0.1}}}}""").Select(e => e.JsonPath).ShouldBe(["$.messiness.faults.typo"]);

    [Fact]
    public void GivenLoadedModel_WhenKeyedMapsRead_ThenOrdinalSortedAndReadOnly()
    {
        // Arrange
        EffectiveModel loaded = LoadOverDefault("""{"canonicals":{"b":"http://example.org/b","B":"http://example.org/B","a":"http://example.org/a"}}""");

        // Act
        IReadOnlyDictionary<string, string> canonicals = loaded.Model.Canonicals;

        // Assert
        canonicals.Keys.ShouldBe([.. canonicals.Keys.Order(StringComparer.Ordinal)]);
        canonicals.Keys.ShouldContain("B");
        Should.Throw<NotSupportedException>(() => ((IDictionary<string, string>)canonicals).Add("c", "http://example.org/c"));
        Should.Throw<NotSupportedException>(() => ((IList<string>)loaded.Model.Panels.Values.First().Items).Add("718-7"));
    }

    [Fact]
    public void GivenMergedJson_WhenMutatedByCaller_ThenEffectiveModelUnchanged()
    {
        // Arrange
        EffectiveModel model = ModelLoader.LoadDefault();

        // Act
        JsonObject merged = model.Merged;
        merged["flavor"] = "changed";

        // Assert
        model.Merged["flavor"]!.GetValue<string>().ShouldBe(CohortInfo.FlavorName);
        ModelHasher.Hash(model.Merged).ShouldBe(model.Hash);
    }

    [Fact]
    public void GivenLayerWithByteOrderMark_WhenRead_ThenParsed() =>
        ModelLoader.ReadLayer("bom", [0xEF, 0xBB, 0xBF, .. "{\"a\":1}"u8]).Patch.ToJsonString().ShouldBe("""{"a":1}""");

    [Theory]
    [InlineData("{\"a\":", "$")]
    [InlineData("[1]", "$")]
    [InlineData("{\"a\":{\"b\":1,\"b\":2}}", "$.a")]
    public void GivenMalformedLayer_WhenRead_ThenErrorNamesLayer(string json, string path)
    {
        // Act
        ModelValidationException exception = Should.Throw<ModelValidationException>(() => ModelLoader.ReadLayer("overlay-x", Encoding.UTF8.GetBytes(json)));

        // Assert
        exception.Errors.Count.ShouldBe(1);
        exception.Errors[0].JsonPath.ShouldBe(path);
        exception.Errors[0].Message.ShouldContain("overlay-x");
    }

    [Fact]
    public void GivenDefaultModel_WhenReferenceSectionsRead_ThenUnitsOfEveryRoleDrugsAndCompoundsAuthored()
    {
        // Act
        CohortModel model = ModelLoader.LoadDefault().Model;

        // Assert
        model.Topology.Units.Values.Select(u => u.Role).Distinct().ShouldBe(["ed", "icu", "ward"], ignoreOrder: true);
        model.Items.Drug.Count.ShouldBeGreaterThanOrEqualTo(12);
        model.Items.Compound.Count.ShouldBeGreaterThanOrEqualTo(2);
        model.Items.Compound.Values.ShouldAllBe(c => c.Ingredients.All(code => model.Items.Drug.ContainsKey(code)));
    }

    [Theory]
    [InlineData("""{"topology":{"units":{"x":{"name":"X","role":"lab","physicalType":"wa"}}}}""", "$.topology.units.x.role")]
    [InlineData("""{"topology":{"units":{"x":{"name":"X","role":"icu","physicalType":"bu"}}}}""", "$.topology.units.x.physicalType")]
    [InlineData("""{"topology":{"units":{"x":{"name":" ","role":"icu","physicalType":"wa"}}}}""", "$.topology.units.x.name")]
    [InlineData("""{"items":{"drug":{"abc":{"display":"x"}}}}""", "$.items.drug.abc")]
    [InlineData("""{"items":{"drug":{"161":{"display":""}}}}""", "$.items.drug.161.display")]
    [InlineData("""{"items":{"compound":{"x":{"display":"x","ingredients":["161","999999"]}}}}""", "$.items.compound.x.ingredients[1]")]
    [InlineData("""{"items":{"compound":{"x":{"display":"x","ingredients":["161","161"]}}}}""", "$.items.compound.x.ingredients[1]")]
    [InlineData("""{"items":{"compound":{"x":{"display":"x","ingredients":["161"]}}}}""", "$.items.compound.x.ingredients")]
    [InlineData("""{"items":{"compound":{"x":{"display":"","ingredients":["161","5224"]}}}}""", "$.items.compound.x.display")]
    public void GivenInvalidReferenceData_WhenLoaded_ThenErrorAtPath(string patch, string path) =>
        LoadOverDefaultErrors(patch).Select(e => e.JsonPath).ShouldBe([path]);

    [Fact]
    public void GivenEmptyDrugCode_WhenLoaded_ThenErrorAtDrugCatalog() =>
        LoadOverDefaultErrors("""{"items":{"drug":{"":{"display":"x"}}}}""").ShouldContain(e => e.JsonPath.StartsWith("$.items.drug", StringComparison.Ordinal));

    [Fact]
    public void GivenTwoCompoundsWithTheSameIngredients_WhenLoaded_ThenErrorAtTheLaterCompound() =>
        LoadOverDefaultErrors("""
            {"items":{"compound":{
              "a-first":{"display":"x","ingredients":["161","5224"]},
              "b-second":{"display":"y","ingredients":["5224","161"]}}}}
            """).Select(e => e.JsonPath).ShouldBe(["$.items.compound.b-second.ingredients"]);

    private static IReadOnlyList<ModelError> LoadErrors(string json) =>
        Should.Throw<ModelValidationException>(() => ModelLoader.Load([Layer("test", json)])).Errors;

    private static EffectiveModel LoadOverDefault(string patch) => ModelLoader.Load([DefaultLayer(), Layer("patch", patch)]);

    private static IReadOnlyList<ModelError> LoadOverDefaultErrors(string patch) =>
        Should.Throw<ModelValidationException>(() => LoadOverDefault(patch)).Errors;

    // A patch setting every panel of the default model to panelPatch, so it tracks the authored panel names.
    private static string PanelsPatch(string panelPatch) =>
        "{\"panels\":{" + string.Join(",", ModelLoader.LoadDefault().Model.Panels.Keys.Select(name => $"\"{name}\":{panelPatch}")) + "}}";

    private static ModelLayer DefaultLayer() => new("default", ModelLoader.LoadDefault().Merged);

    private static ModelLayer Layer(string name, string json) => ModelLoader.ReadLayer(name, Encoding.UTF8.GetBytes(json));
}
