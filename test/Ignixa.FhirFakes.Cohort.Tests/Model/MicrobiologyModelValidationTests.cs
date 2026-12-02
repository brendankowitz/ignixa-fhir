// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

/// <summary>Validation of the microbiology sections: the culture tests, organisms and antibiotics, and the chains that use them.</summary>
public class MicrobiologyModelValidationTests
{
    [Theory]
    [InlineData("display")]
    [InlineData("specimenType")]
    [InlineData("specimenDisplay")]
    public void GivenMicroTestWithoutText_WhenLoaded_ThenErrorAtThatField(string field)
    {
        // Arrange
        var fields = new Dictionary<string, string> { ["display"] = "x", ["specimenType"] = "BLD", ["specimenDisplay"] = "Whole blood" };
        fields[field] = " ";
        string test = string.Join(",", fields.Select(f => $"\"{f.Key}\":\"{f.Value}\""));

        // Act / Assert
        LoadOverDefaultErrors("{\"items\":{\"microTest\":{\"X1\":{" + test + "}}}}").Select(e => e.JsonPath)
            .ShouldBe([$"$.items.microTest.X1.{field}"]);
    }

    [Fact]
    public void GivenMicroTestWithNegativeWeight_WhenLoaded_ThenErrorAtItsWeight() =>
        LoadOverDefaultErrors("""{"items":{"microTest":{"600-7":{"weight":-1}}}}""").Select(e => e.JsonPath).ShouldBe(["$.items.microTest.600-7.weight"]);

    [Theory]
    [InlineData("-0.1")]
    [InlineData("1.5")]
    public void GivenMicroTestPositivityOutsideZeroToOne_WhenLoaded_ThenErrorAtItsPositivity(string positivity) =>
        LoadOverDefaultErrors("{\"items\":{\"microTest\":{\"600-7\":{\"positivity\":" + positivity + "}}}}").Select(e => e.JsonPath)
            .ShouldBe(["$.items.microTest.600-7.positivity"]);

    [Fact]
    public void GivenMicroTestWithoutPositivity_WhenLoaded_ThenPositivityAbsent() =>
        LoadOverDefault("""{"items":{"microTest":{"X1":{"display":"x","specimenType":"BLD","specimenDisplay":"Whole blood"}}}}""").Model.Items.MicroTest["X1"]
            .Positivity.ShouldBeNull();

    [Theory]
    [InlineData("""{"display":" ","resistant":0.1}""", "display")]
    [InlineData("""{"display":"x","resistant":0.1,"weight":-1}""", "weight")]
    [InlineData("""{"display":"x","resistant":1.5}""", "resistant")]
    [InlineData("""{"display":"x","resistant":0.1,"intermediate":-0.1}""", "intermediate")]
    [InlineData("""{"display":"x","resistant":0.7,"intermediate":0.4}""", "intermediate")]
    public void GivenInvalidAntibiotic_WhenLoaded_ThenErrorAtThatField(string antibiotic, string field) =>
        LoadOverDefaultErrors("{\"items\":{\"antibiotic\":{\"X1\":" + antibiotic + "}}}").Select(e => e.JsonPath)
            .ShouldBe([$"$.items.antibiotic.X1.{field}"]);

    [Fact]
    public void GivenAntibioticWithoutResistantShare_WhenLoaded_ThenRejectedNamingIt() =>
        LoadOverDefaultErrors("""{"items":{"antibiotic":{"X1":{"display":"x"}}}}""").ShouldContain(e => e.Message.Contains("resistant"));

    [Fact]
    public void GivenAntibioticWithoutWeightOrIntermediate_WhenLoaded_ThenDefaultsApply()
    {
        // Act
        AntibioticSpec antibiotic = LoadOverDefault("""{"items":{"antibiotic":{"X1":{"display":"x","resistant":0.2}}}}""").Model.Items.Antibiotic["X1"];

        // Assert
        antibiotic.Weight.ShouldBe(1.0);
        antibiotic.Intermediate.ShouldBe(0.0);
    }

    [Theory]
    [InlineData("testToOrganism")]
    [InlineData("organismToSusceptibility")]
    public void GivenMicrobiologyChainChildrenBelowOne_WhenLoaded_ThenErrorAtItsChildren(string chain) =>
        LoadOverDefaultErrors("{\"chains\":{\"" + chain + "\":{\"children\":{\"family\":\"quantiles\",\"knots\":[0,1,2]}}}}")
            .Select(e => e.JsonPath).ShouldBe([$"$.chains.{chain}.children"]);

    [Fact]
    public void GivenUnknownChain_WhenLoaded_ThenErrorNamesEveryKnownChain()
    {
        // Act
        IReadOnlyList<ModelError> errors = LoadOverDefaultErrors(
            """{"chains":{"organismToSusceptibilities":{"share":0.5,"children":{"family":"const","value":1}}}}""");

        // Assert
        errors.Select(e => e.JsonPath).ShouldBe(["$.chains.organismToSusceptibilities"]);
        errors[0].Message.ShouldContain("organismToSusceptibility,");
        errors[0].Message.ShouldContain("testToOrganism");
        errors[0].Message.ShouldContain("requestToDispense");
    }

    [Fact]
    public void GivenMicrobiologyVolumeWithoutPositivelyWeightedTest_WhenLoaded_ThenErrorAtMicroTest()
    {
        // Act
        IReadOnlyList<ModelError> errors = LoadOverDefaultErrors("""{"items":{"microTest":null}}""");

        // Assert
        errors.Select(e => e.JsonPath).ShouldBe(["$.items.microTest"]);
        errors[0].Message.ShouldContain("volumes.microbiology");
    }

    [Fact]
    public void GivenOrganismChainWithoutPositivelyWeightedOrganism_WhenLoaded_ThenErrorAtOrganism()
    {
        // Act
        IReadOnlyList<ModelError> errors = LoadOverDefaultErrors("""{"items":{"organism":null}}""");

        // Assert
        errors.Select(e => e.JsonPath).ShouldBe(["$.items.organism"]);
        errors[0].Message.ShouldContain("chains.testToOrganism");
    }

    [Fact]
    public void GivenSusceptibilityChainWithoutPositivelyWeightedAntibiotic_WhenLoaded_ThenErrorAtAntibiotic()
    {
        // Act
        IReadOnlyList<ModelError> errors = LoadOverDefaultErrors("""{"items":{"antibiotic":null}}""");

        // Assert
        errors.Select(e => e.JsonPath).ShouldBe(["$.items.antibiotic"]);
        errors[0].Message.ShouldContain("chains.organismToSusceptibility");
    }

    [Fact]
    public void GivenNoOrganismChain_WhenLoaded_ThenOrganismAndAntibioticCatalogsMayBeEmpty() =>
        LoadOverDefault("""{"chains":{"testToOrganism":null},"items":{"organism":null,"antibiotic":null}}""").Model.Items.Organism.ShouldBeEmpty();

    [Fact]
    public void GivenNoMicrobiologyVolume_WhenLoaded_ThenMicrobiologyCatalogsMayBeEmpty() =>
        LoadOverDefault("""{"volumes":{"microbiology":null},"items":{"microTest":null,"organism":null,"antibiotic":null}}""").Model.Items.MicroTest.ShouldBeEmpty();

    [Fact]
    public void GivenDefaultModel_WhenLoaded_ThenMicrobiologySectionsAuthoredWithHeadlineSusceptibilityShare()
    {
        // Act
        CohortModel model = ModelLoader.LoadDefault().Model;

        // Assert
        model.Chains.Keys.ShouldBe(["organismToSusceptibility", "requestToAdministration", "requestToDispense", "testToOrganism"]);
        model.Chains["organismToSusceptibility"].Share.ShouldBe(0.35);
        model.Volumes.Microbiology.ShouldNotBeNull().Density.ShouldBe(1.0);
        model.Items.MicroTest.Count.ShouldBeInRange(4, 10);
        model.Items.MicroTest.Values.Select(t => t.SpecimenType).ShouldBeSubsetOf(["BLD", "UR", "SPT", "WND", "CSF", "STL"]);
        model.Items.Organism.Count.ShouldBeInRange(8, 20);
        model.Items.Organism.Keys.ShouldAllBe(code => code.All(char.IsAsciiDigit));
        model.Items.Antibiotic.Count.ShouldBeInRange(10, 24);
        model.Items.Antibiotic.Values.ShouldAllBe(a => a.Resistant + a.Intermediate <= 1);
    }

    private static EffectiveModel LoadOverDefault(string patch) =>
        ModelLoader.Load([new ModelLayer("default", ModelLoader.LoadDefault().Merged), ModelLoader.ReadLayer("patch", Encoding.UTF8.GetBytes(patch))]);

    private static IReadOnlyList<ModelError> LoadOverDefaultErrors(string patch) =>
        Should.Throw<ModelValidationException>(() => LoadOverDefault(patch)).Errors;
}
