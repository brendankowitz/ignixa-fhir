// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

/// <summary>Codes, units and texts the engine writes must be FHIR <c>code</c> and <c>string</c> values.</summary>
public class CodeAndTextValidationTests
{
    [Theory]
    [InlineData("items.lab.718-7.display", "Hemo\u0001globin")]
    [InlineData("items.lab.718-7.unit", " g/dL")]
    [InlineData("items.lab.718-7.unit", "g  dL")]
    [InlineData("items.lab.718-7.unit", "g/dL\u0002")]
    [InlineData("items.diagnosis.I10.display", "\u001fHypertension")]
    [InlineData("items.drug.161.display", "acet\u0000aminophen")]
    [InlineData("items.compound.piperacillin-tazobactam.display", "a\u0001b")]
    [InlineData("items.compound.piperacillin-tazobactam.code", "74169 ")]
    [InlineData("items.microTest.600-7.specimenType", "BLD ")]
    [InlineData("items.microTest.600-7.specimenDisplay", "Blood\u0001")]
    [InlineData("topology.units.ed.name", "Emergency\u0007")]
    public void GivenAValueFhirCannotHold_WhenTheModelIsLoaded_ThenItIsRefusedAtItsPath(string path, string value)
    {
        // Act
        ModelError[] errors = Load(path, JsonValue.Create(value));

        // Assert
        errors.Select(error => error.JsonPath).ShouldBe([path.Split('.').Aggregate("$", ModelPath.Property)]);
    }

    [Theory]
    [InlineData("lab", "718-7", "718-7 ")]
    [InlineData("diagnosis", "I10", "I  10")]
    [InlineData("organism", "112283007", "1122\u000183007")]
    public void GivenACatalogKeyThatIsNoFhirCode_WhenTheModelIsLoaded_ThenItIsRefusedAtItsPath(string catalog, string code, string key)
    {
        // Arrange: a copy of an entry under the bad key.
        JsonNode entry = ModelLoader.LoadDefault().Merged["items"]![catalog]![code]!.DeepClone();

        // Act
        ModelError[] errors = Load(new JsonObject { ["items"] = new JsonObject { [catalog] = new JsonObject { [key] = entry } } });

        // Assert
        errors.Select(error => error.JsonPath).ShouldBe([ModelPath.Property($"$.items.{catalog}", key)]);
    }

    [Theory]
    [InlineData("items.lab.718-7.display", "H\u00e4moglobin \u03bc \ud83e\ude78\tline")]
    [InlineData("items.lab.718-7.unit", "10*3 per uL")]
    public void GivenAValueFhirCanHold_WhenTheModelIsLoaded_ThenItIsAccepted(string path, string value) => Load(path, JsonValue.Create(value)).ShouldBeEmpty();

    [Fact]
    public void GivenAPanelListingAnItemTwice_WhenTheModelIsLoaded_ThenItIsRefusedAtTheSecond() =>
        Load("panels.lactate.items", new JsonArray("2524-7", "2524-7")).Select(error => error.JsonPath).ShouldBe(["$.panels.lactate.items[1]"]);

    private static ModelError[] Load(string path, JsonNode value) => Load((JsonObject)Enumerable.Reverse(path.Split('.')).Aggregate(value, (inner, name) => new JsonObject { [name] = inner }));

    private static ModelError[] Load(JsonObject patch)
    {
        try
        {
            ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("patch", patch)]);
            return [];
        }
        catch (ModelValidationException exception)
        {
            return [.. exception.Errors];
        }
    }
}
