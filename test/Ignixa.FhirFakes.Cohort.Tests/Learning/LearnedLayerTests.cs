// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Verification;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

public class LearnedLayerTests
{
    private static readonly Lazy<EffectiveModel> Default = new(ModelLoader.LoadDefault);

    [Fact]
    public void GivenLearnedCatalog_WhenMadeRelativeToTheDefault_ThenCodesAbsentFromTheCorpusAreAbsentFromTheMergedCatalog()
    {
        // Arrange: a learned diagnosis catalog of one code.
        string kept = Default.Value.Model.Items.Diagnosis.Keys.First();
        JsonObject learned = Layer($$$"""{"items":{"diagnosis":{"{{{kept}}}":{"display":"Learned display","weight":1} } } }""");

        // Act
        CohortModel merged = Merge(LearnedLayer.RelativeTo(Default.Value.Merged, learned).Layer);

        // Assert
        merged.Items.Diagnosis.Keys.ShouldBe([kept]);
        merged.Items.Diagnosis[kept].Display.ShouldBe("Learned display");
        merged.Items.Procedure.Count.ShouldBe(Default.Value.Model.Items.Procedure.Count, "Unlearned catalogs keep the default.");
    }

    [Fact]
    public void GivenABaseEntryWithASystemAndALearnedEntryWithout_WhenMadeRelative_ThenTheMergedEntryHasNoSystem()
    {
        // Arrange: learned over a model naming a code's system, the corpus codes it in the catalog's standard system.
        string kept = Default.Value.Model.Items.Diagnosis.Keys.First();
        JsonObject baseModel = Default.Value.Merged;
        baseModel["items"]!["diagnosis"]![kept]!["system"] = "http://example.org/fhir/CodeSystem/local-a";
        JsonObject learned = Layer($$$"""{"items":{"diagnosis":{"{{{kept}}}":{"display":"Learned display","weight":1} } } }""");

        // Act
        JsonObject layer = LearnedLayer.RelativeTo(baseModel, learned).Layer;

        // Assert
        JsonMergePatch.Apply(baseModel, layer)["items"]!["diagnosis"]![kept]!.AsObject().ContainsKey("system").ShouldBeFalse();
    }

    [Fact]
    public void GivenLearnedSupport_WhenMadeRelativeToTheDefault_ThenTheDefaultProvenanceIsNotCarriedButItsVerificationThresholdsAre()
    {
        // Arrange
        JsonObject learned = Layer("""{"support":{"basis":"learned","patients":12}}""");

        // Act
        CohortModel merged = Merge(LearnedLayer.RelativeTo(Default.Value.Merged, learned).Layer);

        // Assert
        merged.Support.Keys.Order(StringComparer.Ordinal).ShouldBe(["basis", "patients", "verification"]);
        merged.Support["basis"].GetString().ShouldBe("learned");
        VerificationThresholds.Of(merged).ShouldBe(VerificationThresholds.Of(Default.Value.Model));
    }

    [Fact]
    public void GivenLearnedCategoricalWeights_WhenMadeRelativeToTheDefault_ThenTheyReplaceTheDefaultWeights()
    {
        // Arrange: a categorical keyed by codes, merged over an object with more codes.
        JsonObject baseModel = Layer("""{"population":{"sex":{"family":"categorical","weights":{"female":0.5,"male":0.4,"unknown":0.1}}}}""");
        JsonObject learned = Layer("""{"population":{"sex":{"family":"categorical","weights":{"female":0.6,"male":0.4}}}}""");

        // Act
        JsonObject layer = LearnedLayer.RelativeTo(baseModel, learned).Layer;

        // Assert
        JsonMergePatch.Apply(baseModel, layer)["population"]!["sex"]!["weights"]!.ToJsonString().ShouldBe("""{"female":0.6,"male":0.4}""");
    }

    [Fact]
    public void GivenLabCatalogWithoutSomePanelItems_WhenMadeRelativeToTheDefault_ThenPanelsKeepOnlyLearnedItemsWithTheirSubmatrix()
    {
        // Arrange: only the first and third blood count items, nothing else, are learned.
        PanelSpec bloodCount = Default.Value.Model.Panels["blood-count"];
        string first = bloodCount.Items[0];
        string third = bloodCount.Items[2];
        JsonObject learned = Layer($$$"""
            {"items":{"lab":{
              "{{{first}}}":{{{Default.Value.Merged["items"]!["lab"]![first]!.ToJsonString()}}},
              "{{{third}}}":{{{Default.Value.Merged["items"]!["lab"]![third]!.ToJsonString()}}} } } }
            """);

        // Act
        (JsonObject layer, IReadOnlyList<string> removed) = LearnedLayer.RelativeTo(Default.Value.Merged, learned);
        CohortModel merged = Merge(layer);

        // Assert
        merged.Panels.Keys.ShouldBe(["blood-count"]);
        merged.Panels["blood-count"].Items.ShouldBe([first, third]);
        merged.Panels["blood-count"].Correlation!.Select(row => row.ToArray()).ShouldBe(
        [
            [1, bloodCount.Correlation![0][2]],
            [bloodCount.Correlation[2][0], 1],
        ]);
        merged.Baselines.Keys.Order(StringComparer.Ordinal).ShouldBe(
            Default.Value.Model.Baselines.Keys.Where(code => code == first || code == third || InAnotherMeasuredCatalog(code)).Order(StringComparer.Ordinal));
        removed.ShouldContain("$.panels.basic-metabolic");
        removed.ShouldContain("$.panels.blood-count.items");
    }

    [Fact]
    public void GivenLearnedFormularyWithoutACompoundsIngredient_WhenMadeRelativeToTheDefault_ThenTheCompoundIsRemoved()
    {
        // Arrange: the formulary of the first compound's first ingredient alone.
        (string name, CompoundSpec compound) = Default.Value.Model.Items.Compound.First(entry => entry.Value.Ingredients.Count > 1);
        string ingredient = compound.Ingredients[0];
        JsonObject learned = Layer($$$"""{"items":{"drug":{"{{{ingredient}}}":{{{Default.Value.Merged["items"]!["drug"]![ingredient]!.ToJsonString()}}} } } }""");

        // Act
        (JsonObject layer, IReadOnlyList<string> removed) = LearnedLayer.RelativeTo(Default.Value.Merged, learned);

        // Assert
        JsonMergePatch.Apply(Default.Value.Merged, layer)["items"]!["compound"]!.AsObject().ContainsKey(name).ShouldBeFalse();
        removed.ShouldContain(ModelPath.Property("$.items.compound", name));
    }

    [Fact]
    public void GivenLearnedFormulary_WhenMadeRelativeToTheDefault_ThenNoCompoundKeepsItsWeightBesideTheLearnedShares()
    {
        // Arrange: a formulary is learned only from a corpus without compound picks, as shares of its picks that sum to 1.
        JsonObject drugs = Default.Value.Merged["items"]!["drug"]!.DeepClone().AsObject();
        foreach ((_, JsonNode? drug) in drugs)
        {
            drug!["weight"] = 1.0 / drugs.Count;
        }

        JsonObject learned = new() { ["items"] = new JsonObject { ["drug"] = drugs } };

        // Act
        (JsonObject layer, IReadOnlyList<string> removed) = LearnedLayer.RelativeTo(Default.Value.Merged, learned);

        // Assert
        Merge(layer).Items.Compound.ShouldBeEmpty();
        removed.ShouldBe(Default.Value.Model.Items.Compound.Keys.Select(name => ModelPath.Property("$.items.compound", name)), ignoreOrder: true);
    }

    [Fact]
    public void GivenLearnedFormularyWithACompoundsOwnCode_WhenMadeRelativeToTheDefault_ThenTheCompoundIsRemovedAndTheModelLoads()
    {
        // Arrange: a corpus coding a combination inline gives the learned formulary a drug with the compound's own code.
        (string name, CompoundSpec compound) = Default.Value.Model.Items.Compound.First(entry => entry.Value.Code is not null);
        JsonObject drugs = Default.Value.Merged["items"]!["drug"]!.DeepClone().AsObject();
        drugs[compound.Code!] = new JsonObject { ["display"] = "Learned combination", ["weight"] = 1 };
        JsonObject learned = new() { ["items"] = new JsonObject { ["drug"] = drugs } };

        // Act
        (JsonObject layer, IReadOnlyList<string> removed) = LearnedLayer.RelativeTo(Default.Value.Merged, learned);
        CohortModel merged = Merge(layer);

        // Assert
        merged.Items.Compound.ShouldNotContainKey(name);
        merged.Items.Drug.ShouldContainKey(compound.Code!);
        removed.ShouldContain(ModelPath.Property("$.items.compound", name));
    }

    [Fact]
    public void GivenTheLearnedLayer_WhenMadeRelative_ThenNeitherInputChanges()
    {
        // Arrange
        JsonObject learned = Layer("""{"items":{"diagnosis":{"A41.9":{"display":"Sepsis","weight":1}}},"support":{"basis":"learned"}}""");
        string learnedBefore = learned.ToJsonString();
        string baseBefore = Default.Value.Merged.ToJsonString();

        // Act
        LearnedLayer.RelativeTo(Default.Value.Merged, learned);

        // Assert
        learned.ToJsonString().ShouldBe(learnedBefore);
        Default.Value.Merged.ToJsonString().ShouldBe(baseBefore);
    }

    private static bool InAnotherMeasuredCatalog(string code) =>
        Default.Value.Model.Items.MeasuredCatalogs().Any(catalog => catalog.Name != "lab" && catalog.Catalog.ContainsKey(code));

    private static JsonObject Layer(string json) => (JsonObject)JsonNode.Parse(json)!;

    private static CohortModel Merge(JsonObject layer) =>
        ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("learned", layer)]).Model;
}
