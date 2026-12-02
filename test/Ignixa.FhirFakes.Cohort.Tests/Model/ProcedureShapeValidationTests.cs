// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

/// <summary>Validation of a procedure code's optional SNOMED CT category and body site.</summary>
public class ProcedureShapeValidationTests
{
    [Theory]
    [InlineData("procedure")]
    [InlineData("edProcedure")]
    [InlineData("icuProcedure")]
    public void GivenProcedureCodeWithCategoryAndBodySite_WhenLoaded_ThenBothAreKept(string catalog)
    {
        // Act
        CodedItemSpec item = LoadOverDefault(
            "{\"items\":{\"" + catalog + "\":{\"X1\":{\"display\":\"x\",\"category\":\"387713003\",\"categoryDisplay\":\"Surgical procedure\","
            + "\"bodySite\":\"44567001\",\"bodySiteDisplay\":\"Tracheal structure\"}}}}").Model.Items.CodedCatalogs().Single(c => c.Name == catalog).Catalog["X1"];

        // Assert
        (item.Category, item.CategoryDisplay, item.BodySite, item.BodySiteDisplay).ShouldBe(("387713003", "Surgical procedure", "44567001", "Tracheal structure"));
    }

    [Theory]
    [InlineData("\"category\":\"387713003\"", "categoryDisplay")]
    [InlineData("\"categoryDisplay\":\"Surgical procedure\"", "category")]
    [InlineData("\"bodySite\":\"44567001\"", "bodySiteDisplay")]
    [InlineData("\"bodySiteDisplay\":\"Tracheal structure\"", "bodySite")]
    [InlineData("\"category\":\" \",\"categoryDisplay\":\"Surgical procedure\"", "category")]
    [InlineData("\"bodySite\":\"44567001\",\"bodySiteDisplay\":\" \"", "bodySiteDisplay")]
    public void GivenHalfOrBlankPair_WhenLoaded_ThenErrorAtTheMissingField(string fields, string field) =>
        LoadOverDefaultErrors("{\"items\":{\"icuProcedure\":{\"X1\":{\"display\":\"x\"," + fields + "}}}}").Select(e => e.JsonPath)
            .ShouldBe([$"$.items.icuProcedure.X1.{field}"]);

    [Theory]
    [InlineData("diagnosis")]
    [InlineData("homeMedication")]
    [InlineData("organism")]
    [InlineData("datetimeEvent")]
    public void GivenCategoryOnANonProcedureCatalog_WhenLoaded_ThenErrorAtTheCategory(string catalog) =>
        LoadOverDefaultErrors("{\"items\":{\"" + catalog + "\":{\"X1\":{\"display\":\"x\",\"category\":\"387713003\",\"categoryDisplay\":\"Surgical procedure\"}}}}")
            .Select(e => e.JsonPath).ShouldContain($"$.items.{catalog}.X1.category");

    private static EffectiveModel LoadOverDefault(string patch) =>
        ModelLoader.Load([new ModelLayer("default", ModelLoader.LoadDefault().Merged), ModelLoader.ReadLayer("patch", Encoding.UTF8.GetBytes(patch))]);

    private static IReadOnlyList<ModelError> LoadOverDefaultErrors(string patch) =>
        Should.Throw<ModelValidationException>(() => LoadOverDefault(patch)).Errors;
}
