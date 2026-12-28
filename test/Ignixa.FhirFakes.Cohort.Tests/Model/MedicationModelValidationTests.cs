// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

/// <summary>Validation of the medication sections: formulary weights, the groups that pick from it, and chains.</summary>
public class MedicationModelValidationTests
{
    private static readonly string[] FormularyGroups = ["medication", "edMedication", "icuMedication"];

    [Theory]
    [InlineData("requestToDispense")]
    [InlineData("requestToAdministration")]
    public void GivenChainChildrenBelowOne_WhenLoaded_ThenErrorAtItsChildren(string chain) =>
        LoadOverDefaultErrors("{\"chains\":{\"" + chain + "\":{\"children\":{\"family\":\"quantiles\",\"knots\":[0,1,2]}}}}")
            .Select(e => e.JsonPath).ShouldBe([$"$.chains.{chain}.children"]);

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    public void GivenChainShareOutsideUnitInterval_WhenLoaded_ThenErrorAtItsShare(double share) =>
        LoadOverDefaultErrors("{\"chains\":{\"requestToDispense\":{\"share\":" + share.ToString(CultureInfo.InvariantCulture) + "}}}")
            .Select(e => e.JsonPath).ShouldBe(["$.chains.requestToDispense.share"]);

    [Fact]
    public void GivenUnknownChain_WhenLoaded_ThenErrorNamesTheKnownChains()
    {
        // Act
        IReadOnlyList<ModelError> errors = LoadOverDefaultErrors(
            """{"chains":{"requestToDispence":{"share":0.5,"children":{"family":"const","value":1}}}}""");

        // Assert
        errors.Select(e => e.JsonPath).ShouldBe(["$.chains.requestToDispence"]);
        errors[0].Message.ShouldContain("requestToAdministration");
        errors[0].Message.ShouldContain("requestToDispense");
    }

    [Theory]
    [InlineData("drug", "161")]
    [InlineData("compound", "piperacillin-tazobactam")]
    public void GivenFormularyEntryWithNegativeWeight_WhenLoaded_ThenErrorAtItsWeight(string catalog, string key) =>
        LoadOverDefaultErrors("{\"items\":{\"" + catalog + "\":{\"" + key + "\":{\"weight\":-1}}}}")
            .Select(e => e.JsonPath).ShouldBe([$"$.items.{catalog}.{key}.weight"]);

    [Theory]
    [InlineData("medication")]
    [InlineData("edMedication")]
    [InlineData("icuMedication")]
    public void GivenFormularyGroupWithoutPositivelyWeightedEntry_WhenLoaded_ThenErrorAtDrug(string group)
    {
        // Arrange: keep only the group under test, and zero every drug and compound weight.
        string otherGroups = string.Join(",", FormularyGroups.Where(g => g != group).Select(g => $"\"{g}\":null"));
        string zeroDrugs = string.Join(",", ModelLoader.LoadDefault().Model.Items.Drug.Keys.Select(code => $"\"{code}\":{{\"weight\":0}}"));
        string zeroCompounds = string.Join(",", ModelLoader.LoadDefault().Model.Items.Compound.Keys.Select(name => $"\"{name}\":{{\"weight\":0}}"));

        // Act
        IReadOnlyList<ModelError> errors = LoadOverDefaultErrors(
            "{\"volumes\":{" + otherGroups + "},\"items\":{\"drug\":{" + zeroDrugs + "},\"compound\":{" + zeroCompounds + "}}}");

        // Assert
        errors.Select(e => e.JsonPath).ShouldBe(["$.items.drug"]);
        errors[0].Message.ShouldContain($"volumes.{group}");
    }

    [Fact]
    public void GivenOnlyACompoundWeighted_WhenLoaded_ThenValid()
    {
        // Arrange
        string zeroDrugs = string.Join(",", ModelLoader.LoadDefault().Model.Items.Drug.Keys.Select(code => $"\"{code}\":{{\"weight\":0}}"));

        // Act / Assert
        LoadOverDefault("{\"items\":{\"drug\":{" + zeroDrugs + "}}}").Model.Items.Compound.Values.ShouldContain(c => c.Weight > 0);
    }

    [Fact]
    public void GivenFormularyEntriesWithoutWeight_WhenLoaded_ThenWeightDefaultsToOne()
    {
        // Act
        ItemsSection items = LoadOverDefault("""
            {"items":{"drug":{"99999":{"display":"x"}},"compound":{"x":{"display":"x","ingredients":["161","99999"]}}}}
            """).Model.Items;

        // Assert
        items.Drug["99999"].Weight.ShouldBe(1.0);
        items.Compound["x"].Weight.ShouldBe(1.0);
    }

    [Fact]
    public void GivenNoMedicationVolumesAndNoFormulary_WhenLoaded_ThenValid() =>
        LoadOverDefault("""
            {"volumes":{"medication":null,"edMedication":null,"edMedicationStatement":null,"icuMedication":null},
             "items":{"drug":null,"compound":null,"homeMedication":null},"chains":null}
            """).Model.Items.Drug.ShouldBeEmpty();

    [Fact]
    public void GivenDefaultModel_WhenLoaded_ThenMedicationSectionsAuthoredWithHeadlineChainShares()
    {
        // Act
        CohortModel model = ModelLoader.LoadDefault().Model;

        // Assert
        model.Chains.Keys.ShouldBe(["organismToSusceptibility", "requestToAdministration", "requestToDispense", "testToOrganism"]);
        model.Chains["requestToDispense"].Share.ShouldBe(0.81);
        model.Chains["requestToAdministration"].Share.ShouldBe(0.39);
        model.Items.HomeMedication.Count.ShouldBeInRange(12, 25);
        model.Items.HomeMedication.Keys.ShouldAllBe(code => code.All(char.IsAsciiDigit));
        model.Items.Drug.Values.ShouldContain(drug => drug.Weight == 0, "an ingredient-only drug is never ordered alone");
        new[] { model.Volumes.Medication, model.Volumes.EdMedication, model.Volumes.EdMedicationStatement, model.Volumes.IcuMedication }
            .ShouldAllBe(group => group != null && group.Density == 1.0);
    }

    [Fact]
    public void GivenDefaultModel_WhenLoaded_ThenEveryPickableEntryIsDosedAndEveryCompoundCoded()
    {
        // Act
        ItemsSection items = ModelLoader.LoadDefault().Model.Items;

        // Assert
        items.Drug.Values.Where(drug => drug.Weight > 0).ShouldAllBe(drug => drug.Dosing != null);
        items.Compound.Values.ShouldAllBe(compound => compound.Code != null && compound.Dosing != null);
        items.Drug.Values.Concat<object>(items.Compound.Values).ShouldContain(entry => RateOf(entry) != null, "an infused entry is given at a rate");
        items.Drug.Values.Concat<object>(items.Compound.Values).ShouldContain(entry => RateOf(entry) == null && DosingOf(entry) != null, "a single dose has no rate");
    }

    [Fact]
    public void GivenDosing_WhenLoaded_ThenFieldsRoundTrip()
    {
        // Act
        DosingSpec dosing = LoadOverDefault("""
            {"items":{"drug":{"161":{"dosing":{"dose":0.5,"unit":"g","route":"47625008","method":"422145002","frequency":"Q8H",
              "infusionMinutes":30,"rate":1,"rateUnit":"g/h"}}}}}
            """).Model.Items.Drug["161"].Dosing!;

        // Assert
        dosing.ShouldBe(new DosingSpec
        {
            Dose = 0.5,
            Unit = "g",
            Route = "47625008",
            Method = "422145002",
            Frequency = "Q8H",
            InfusionMinutes = 30,
            Rate = 1,
            RateUnit = "g/h",
        });
    }

    [Theory]
    [InlineData("\"dose\":0", "dose")]
    [InlineData("\"dose\":-1", "dose")]
    [InlineData("\"unit\":\"tablet\"", "unit")]
    [InlineData("\"route\":\"oral\"", "route")]
    [InlineData("\"method\":\"\"", "method")]
    [InlineData("\"frequency\":\"Q12H\"", "frequency")]
    [InlineData("\"infusionMinutes\":0", "infusionMinutes")]
    [InlineData("\"rate\":5", "rateUnit")]
    [InlineData("\"rateUnit\":\"mg/h\"", "rate")]
    [InlineData("\"rate\":5,\"rateUnit\":\"drops/h\"", "rateUnit")]
    [InlineData("\"rate\":0,\"rateUnit\":\"mg/h\"", "rate")]
    [InlineData("\"rate\":5,\"rateUnit\":\"mL/h\"", "rateUnit")]
    [InlineData("\"rate\":5,\"rateUnit\":\"mg/dL\"", "rateUnit")]
    public void GivenInvalidDosingField_WhenLoaded_ThenErrorAtThatField(string field, string path) =>
        LoadOverDefaultErrors("{\"items\":{\"drug\":{\"161\":{\"dosing\":{" + Dosing(field) + "}}}}}")
            .Select(e => e.JsonPath).ShouldBe([$"$.items.drug.161.dosing.{path}"]);

    [Fact]
    public void GivenCompoundDosingWithoutUnit_WhenLoaded_ThenErrorAtTheCompoundsUnit() =>
        LoadOverDefaultErrors("""
            {"items":{"compound":{"piperacillin-tazobactam":{"dosing":{"dose":1,"unit":null,"route":"47625008","method":"422145002","frequency":"QD"}}}}}
            """).Select(e => e.JsonPath).ShouldBe(["$.items.compound.piperacillin-tazobactam.dosing.unit"]);

    [Theory]
    [InlineData("\"code\":\" \"", "code")]
    [InlineData("\"code\":\"161\"", "code")]
    [InlineData("\"system\":\"not a uri\"", "system")]
    [InlineData("\"system\":\"http://ignixa.dev/fhir/cohort/CodeSystem/local\"", "system")]
    [InlineData("\"code\":null,\"system\":\"http://example.org/system\"", "system")]
    public void GivenInvalidCompoundCode_WhenLoaded_ThenErrorAtThatField(string fields, string path) =>
        LoadOverDefaultErrors("{\"items\":{\"compound\":{\"piperacillin-tazobactam\":{" + fields + "}}}}")
            .Select(e => e.JsonPath).ShouldBe([$"$.items.compound.piperacillin-tazobactam.{path}"]);

    [Fact]
    public void GivenTwoCompoundsWithOneCode_WhenLoaded_ThenErrorAtTheSecondsCode() =>
        LoadOverDefaultErrors("""
            {"items":{"compound":{"x":{"display":"x","code":"74169","ingredients":["161","5224"]}}}}
            """).Select(e => e.JsonPath).ShouldBe(["$.items.compound.x.code"]);

    [Fact]
    public void GivenEntriesWithoutDosingOrCode_WhenLoaded_ThenValid()
    {
        // Act
        ItemsSection items = LoadOverDefault("""
            {"items":{"drug":{"161":{"dosing":null}},"compound":{"piperacillin-tazobactam":{"code":null,"dosing":null}}}}
            """).Model.Items;

        // Assert
        items.Drug["161"].Dosing.ShouldBeNull();
        items.Compound["piperacillin-tazobactam"].Code.ShouldBeNull();
        items.Compound["piperacillin-tazobactam"].Dosing.ShouldBeNull();
    }

    private static string Dosing(string field)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["dose"] = "\"dose\":1000",
            ["unit"] = "\"unit\":\"mg\"",
            ["route"] = "\"route\":\"26643006\"",
            ["method"] = "\"method\":\"421521009\"",
            ["frequency"] = "\"frequency\":\"Q6H\"",
        };
        string name = field[1..field.IndexOf('"', 1)];
        fields.Remove(name);
        return string.Join(",", [.. fields.Values, field]);
    }

    private static DosingSpec? DosingOf(object entry) => entry switch
    {
        DrugSpec drug => drug.Dosing,
        CompoundSpec compound => compound.Dosing,
        _ => null,
    };

    private static double? RateOf(object entry) => DosingOf(entry)?.Rate;

    private static EffectiveModel LoadOverDefault(string patch) =>
        ModelLoader.Load([new ModelLayer("default", ModelLoader.LoadDefault().Merged), ModelLoader.ReadLayer("patch", Encoding.UTF8.GetBytes(patch))]);

    private static IReadOnlyList<ModelError> LoadOverDefaultErrors(string patch) =>
        Should.Throw<ModelValidationException>(() => LoadOverDefault(patch)).Errors;
}
