// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Emit;

public class UcumTests
{
    private static readonly string[] Catalogs = ["lab", "chart", "output", "edTriage", "edVitalSigns"];

    [Theory]
    [InlineData("mg/dL")]
    [InlineData("10*3/uL")]
    [InlineData("[pH]")]
    [InlineData("{INR}")]
    [InlineData("mm[Hg]")]
    [InlineData("/min")]
    [InlineData("%")]
    [InlineData("Cel")]
    public void GivenKnownUcumCode_WhenChecked_ThenIsCode(string unit) =>
        Ucum.IsCode(unit).ShouldBeTrue();

    [Theory]
    [InlineData("")]
    [InlineData("mmHg")]
    [InlineData("bpm")]
    [InlineData("IU/L")]
    [InlineData("ML")]
    [InlineData("cc")]
    [InlineData("mm Hg")]
    [InlineData("°C")]
    [InlineData("MG/DL")]
    public void GivenTextOutsideTheKnownCodes_WhenChecked_ThenNotCode(string unit) =>
        Ucum.IsCode(unit).ShouldBeFalse();

    [Theory]
    [InlineData(1000, "mL", 100, "mL/h", 36_000)]
    [InlineData(4, "mg", 5, "ug/min", 48_000)]
    [InlineData(4.5, "g", 9, "g/h", 1_800)]
    [InlineData(500, "mg", 1, "g/h", 1_800)]
    [InlineData(5000, "[iU]", 1000, "[iU]/h", 18_000)]
    [InlineData(1, "mL", 1, "L/min", 0.06)]
    public void GivenADoseAndARateOfItsKind_WhenTheInfusionIsTimed_ThenItLastsTheDoseOverTheRate(double dose, string unit, double rate, string rateUnit, double seconds) =>
        Ucum.InfusionSeconds(dose, unit, rate, rateUnit).ShouldNotBeNull().ShouldBe(seconds, 1e-9);

    [Theory]
    [InlineData("mg", "mL/h")]
    [InlineData("mg", "mg/dL")]
    [InlineData("mg", "mg")]
    [InlineData("meq", "g/h")]
    public void GivenARateOfAnotherKind_WhenTheInfusionIsTimed_ThenNone(string unit, string rateUnit) =>
        Ucum.InfusionSeconds(1, unit, 1, rateUnit).ShouldBeNull();

    [Fact]
    public void GivenChartItemWithNonUcumUnit_WhenGenerated_ThenItsQuantitiesCarryTheTextAloneAndUcumItemsCarryTheCode()
    {
        // Arrange: heart rate in a common but non-UCUM spelling; blood pressure keeps its UCUM mm[Hg].
        EffectiveModel model = EngineRuns.Patched("""{"items":{"chart":{"8867-4":{"unit":"bpm"}}}}""");

        // Act
        List<JsonObject> quantities =
        [
            .. EngineRuns.Parse(EngineRuns.Generate(model, 42, 0, 5), ResourceKind.IcuChartObservation)
                .Select(resource => (Code: (string)resource["code"]!["coding"]![0]!["code"]!, Quantity: resource["valueQuantity"]?.AsObject()))
                .Where(entry => entry.Code is "8867-4" or "8480-6")
                .Select(entry => entry.Quantity!),
        ];

        // Assert
        List<JsonObject> heartRates = [.. quantities.Where(quantity => (string?)quantity["unit"] == "bpm")];
        List<JsonObject> pressures = [.. quantities.Where(quantity => (string?)quantity["unit"] == "mm[Hg]")];
        heartRates.ShouldNotBeEmpty();
        pressures.ShouldNotBeEmpty();
        heartRates.Select(quantity => string.Join(",", quantity.Select(property => property.Key))).Distinct().ShouldBe(["value,unit"]);
        pressures.Select(quantity => $"{string.Join(",", quantity.Select(property => property.Key))} {quantity["system"]} {quantity["code"]}").Distinct()
            .ShouldBe(["value,unit,system,code http://unitsofmeasure.org mm[Hg]"]);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("golden")]
    public void GivenShippedAndGoldenModels_WhenUnitsRead_ThenEveryMeasuredItemUnitIsKnown(string model)
    {
        // Arrange
        JsonObject items = (model == "default" ? ModelLoader.LoadDefault() : EngineRuns.GoldenModel).Merged["items"]!.AsObject();

        // Act
        string[] units =
        [
            .. Catalogs
                .Where(catalog => items[catalog] is JsonObject)
                .SelectMany(catalog => items[catalog]!.AsObject().Select(item => (string)item.Value!["unit"]!))
                .Distinct(),
        ];

        // Assert
        units.ShouldNotBeEmpty();
        units.Where(unit => !Ucum.Known.Contains(unit)).ShouldBeEmpty();
    }
}
