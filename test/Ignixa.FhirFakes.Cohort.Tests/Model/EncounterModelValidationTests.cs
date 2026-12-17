// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

/// <summary>
/// <c>topology.admitSource</c> and <c>topology.dischargeDisposition</c> weigh codes of their HL7 code systems, apart from the
/// code the engine reserves for the skeleton (<c>emd</c> for ED arrivals, <c>exp</c> for in-hospital deaths).
/// </summary>
public class EncounterModelValidationTests
{
    [Theory]
    [InlineData("admitSource", "emd")]
    [InlineData("dischargeDisposition", "exp")]
    public void GivenReservedCode_WhenLoaded_ThenErrorAtItsWeight(string element, string code)
    {
        // Act
        IReadOnlyList<ModelError> errors = LoadOverDefaultErrors("{\"topology\":{\"" + element + "\":{\"weights\":{\"" + code + "\":1}}}}");

        // Assert
        errors.Select(e => e.JsonPath).ShouldBe([$"$.topology.{element}.weights.{code}"]);
        errors[0].Message.ShouldContain("reserved");
    }

    [Theory]
    [InlineData("admitSource", "home")]
    [InlineData("dischargeDisposition", "emd")]
    [InlineData("dischargeDisposition", "Home")]
    public void GivenCodeOutsideItsCodeSystem_WhenLoaded_ThenErrorListsTheAllowedCodes(string element, string code)
    {
        // Act
        IReadOnlyList<ModelError> errors = LoadOverDefaultErrors("{\"topology\":{\"" + element + "\":{\"weights\":{\"" + code + "\":1}}}}");

        // Assert
        errors.Select(e => e.JsonPath).ShouldBe([$"$.topology.{element}.weights.{code}"]);
        errors[0].Message.ShouldContain(element == "admitSource" ? "hosp-trans" : "snf");
    }

    [Theory]
    [InlineData("admitSource")]
    [InlineData("dischargeDisposition")]
    public void GivenNumericDistribution_WhenLoaded_ThenCategoricalRequired(string element) =>
        LoadOverDefaultErrors("{\"topology\":{\"" + element + "\":{\"family\":\"const\",\"value\":1,\"weights\":null}}}")
            .ShouldAllBe(e => e.JsonPath.StartsWith($"$.topology.{element}", StringComparison.Ordinal));

    [Fact]
    public void GivenBothAbsent_WhenLoaded_ThenValid() =>
        LoadOverDefault("""{"topology":{"admitSource":null,"dischargeDisposition":null}}""").Model.Topology.AdmitSource.ShouldBeNull();

    [Fact]
    public void GivenDefaultModel_WhenLoaded_ThenBothAuthoredWithoutReservedCodes()
    {
        // Act
        TopologySection topology = ModelLoader.LoadDefault().Model.Topology;

        // Assert
        topology.AdmitSource!.Weights!.Keys.ShouldNotContain("emd");
        topology.AdmitSource.Weights.Keys.ShouldContain("hosp-trans");
        topology.DischargeDisposition!.Weights!.Keys.ShouldNotContain("exp");
        topology.DischargeDisposition.Weights.Keys.ShouldContain("home");
    }

    private static EffectiveModel LoadOverDefault(string patch) =>
        ModelLoader.Load([new ModelLayer("default", ModelLoader.LoadDefault().Merged), ModelLoader.ReadLayer("patch", Encoding.UTF8.GetBytes(patch))]);

    private static IReadOnlyList<ModelError> LoadOverDefaultErrors(string patch) =>
        Should.Throw<ModelValidationException>(() => LoadOverDefault(patch)).Errors;
}
