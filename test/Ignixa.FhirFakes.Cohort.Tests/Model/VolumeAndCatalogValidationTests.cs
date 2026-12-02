// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

/// <summary>
/// Every volume group and every coded catalog is validated, found by reflection over the model records so a group
/// or catalog added later cannot be skipped silently.
/// </summary>
public class VolumeAndCatalogValidationTests
{
    private static readonly string[] CodedGroups = ["diagnosis", "edDiagnosis", "procedure", "edProcedure", "procedureEvent", "edMedicationStatement", "datetimeEvent"];

    public static TheoryData<string> VolumeGroups() => [.. JsonNames(typeof(VolumesSection), typeof(VolumeGroup))];

    public static TheoryData<string> CodedCatalogs() => [.. JsonNames(typeof(ItemsSection), typeof(IReadOnlyDictionary<string, CodedItemSpec>))];

    public static TheoryData<string> MeasuredCatalogs() => [.. JsonNames(typeof(ItemsSection), typeof(IReadOnlyDictionary<string, ItemSpec>))];

    [Fact]
    public void GivenModelRecords_WhenReflected_ThenEveryGroupAndCatalogIsInTheTheories()
    {
        // Act / Assert: the theories below are only as good as the reflection that feeds them.
        JsonNames(typeof(VolumesSection), typeof(VolumeGroup))
            .ShouldBe(
            [
                "chart", "datetimeEvent", "diagnosis", "edDiagnosis", "edMedication", "edMedicationStatement", "edProcedure", "edTriage", "edVitalSigns",
                "icuMedication", "lab", "medication", "microbiology", "output", "procedure", "procedureEvent",
            ],
            ignoreOrder: true);
        JsonNames(typeof(ItemsSection), typeof(IReadOnlyDictionary<string, CodedItemSpec>))
            .ShouldBe(["datetimeEvent", "diagnosis", "edProcedure", "homeMedication", "icuProcedure", "organism", "procedure"], ignoreOrder: true);
        JsonNames(typeof(ItemsSection), typeof(IReadOnlyDictionary<string, ItemSpec>))
            .ShouldBe(["chart", "edTriage", "edVitalSigns", "lab", "output"], ignoreOrder: true);
    }

    [Fact]
    public void GivenItemsSection_WhenReflected_ThenEveryCatalogHasAKnownEntryType()
    {
        // Arrange: each entry type has its own validation; a catalog of a new type needs its own before it joins this list.
        Type[] validatedEntryTypes = [typeof(ItemSpec), typeof(DrugSpec), typeof(CompoundSpec), typeof(CodedItemSpec), typeof(MicroTestSpec), typeof(AntibioticSpec)];

        // Act
        Dictionary<string, Type> entryTypes = CohortJson.Options.GetTypeInfo(typeof(ItemsSection)).Properties
            .ToDictionary(p => p.Name, p => p.PropertyType.GetGenericArguments().Single(t => t != typeof(string)));

        // Assert
        entryTypes.Values.ShouldAllBe(type => validatedEntryTypes.Contains(type));
        entryTypes.Where(p => p.Value == typeof(MicroTestSpec)).Select(p => p.Key).ShouldBe(["microTest"]);
        entryTypes.Where(p => p.Value == typeof(AntibioticSpec)).Select(p => p.Key).ShouldBe(["antibiotic"]);
    }

    [Theory]
    [MemberData(nameof(VolumeGroups))]
    public void GivenVolumeGroupWithNegativeDensity_WhenLoaded_ThenErrorAtItsDensity(string group) =>
        LoadOverDefaultErrors("{\"volumes\":{\"" + group + "\":{\"density\":-1}}}").Select(e => e.JsonPath).ShouldBe([$"$.volumes.{group}.density"]);

    [Theory]
    [MemberData(nameof(VolumeGroups))]
    public void GivenVolumeGroupMissingABin_WhenLoaded_ThenErrorAtItsCounts(string group) =>
        LoadOverDefaultErrors("{\"volumes\":{\"" + group + "\":{\"counts\":{\"long\":null}}}}").Select(e => e.JsonPath).ShouldBe([$"$.volumes.{group}.counts"]);

    [Theory]
    [MemberData(nameof(CodedCatalogs))]
    public void GivenCodedItemWithoutDisplay_WhenLoaded_ThenErrorAtItsDisplay(string catalog) =>
        LoadOverDefaultErrors("{\"items\":{\"" + catalog + "\":{\"X1\":{\"display\":\"\",\"weight\":1}}}}").Select(e => e.JsonPath)
            .ShouldBe([$"$.items.{catalog}.X1.display"]);

    [Theory]
    [MemberData(nameof(CodedCatalogs))]
    public void GivenCodedItemWithNegativeWeight_WhenLoaded_ThenErrorAtItsWeight(string catalog) =>
        LoadOverDefaultErrors("{\"items\":{\"" + catalog + "\":{\"X1\":{\"display\":\"x\",\"weight\":-1}}}}").Select(e => e.JsonPath)
            .ShouldBe([$"$.items.{catalog}.X1.weight"]);

    [Theory]
    [MemberData(nameof(MeasuredCatalogs))]
    public void GivenMeasuredItemWithoutDisplayOrUnit_WhenLoaded_ThenErrorsAtBoth(string catalog) =>
        LoadOverDefaultErrors(
                "{\"items\":{\"" + catalog + "\":{\"X1\":{\"display\":\"\",\"unit\":\" \",\"values\":{\"family\":\"const\",\"value\":1}}}}}")
            .Select(e => e.JsonPath).ShouldBe([$"$.items.{catalog}.X1.display", $"$.items.{catalog}.X1.unit"]);

    [Theory]
    [InlineData("diagnosis", "diagnosis")]
    [InlineData("edDiagnosis", "diagnosis")]
    [InlineData("procedure", "procedure")]
    [InlineData("edProcedure", "edProcedure")]
    [InlineData("procedureEvent", "icuProcedure")]
    [InlineData("edMedicationStatement", "homeMedication")]
    [InlineData("datetimeEvent", "datetimeEvent")]
    public void GivenVolumeGroupWithoutPositivelyWeightedCode_WhenLoaded_ThenErrorAtItsCatalog(string group, string catalog)
    {
        // Arrange: keep only the group under test, so the error is its own.
        string otherGroups = string.Join(",", CodedGroups.Where(g => g != group).Select(g => $"\"{g}\":null"));

        // Act
        IReadOnlyList<ModelError> errors = LoadOverDefaultErrors(
            "{\"volumes\":{" + otherGroups + "},\"items\":{\"" + catalog + "\":null}}");

        // Assert
        errors.Select(e => e.JsonPath).ShouldBe([$"$.items.{catalog}"]);
        errors[0].Message.ShouldContain($"volumes.{group}");
    }

    [Fact]
    public void GivenNoDiagnosisVolumesAndNoCatalogs_WhenLoaded_ThenValid() =>
        LoadOverDefault("""
            {"volumes":{"diagnosis":null,"edDiagnosis":null,"procedure":null,"edProcedure":null,"procedureEvent":null},
             "items":{"diagnosis":null,"procedure":null,"edProcedure":null,"icuProcedure":null}}
            """).Model.Items.Diagnosis.ShouldBeEmpty();

    [Fact]
    public void GivenCodedItemWithoutWeight_WhenLoaded_ThenWeightDefaultsToOne() =>
        LoadOverDefault("""{"items":{"diagnosis":{"X1":{"display":"x"}}}}""").Model.Items.Diagnosis["X1"].Weight.ShouldBe(1.0);

    [Fact]
    public void GivenDefaultModel_WhenLoaded_ThenDiagnosisAndProcedureSectionsAuthored()
    {
        // Act
        CohortModel model = ModelLoader.LoadDefault().Model;

        // Assert
        model.Items.Diagnosis.Count.ShouldBeInRange(15, 25);
        model.Items.Diagnosis.Keys.ShouldContain("A41.9");
        model.Items.Procedure.Count.ShouldBeInRange(8, 14);
        model.Items.EdProcedure.Count.ShouldBeInRange(6, 12);
        model.Items.IcuProcedure.Count.ShouldBeInRange(8, 14);
        new[] { model.Volumes.Diagnosis, model.Volumes.EdDiagnosis, model.Volumes.Procedure, model.Volumes.EdProcedure, model.Volumes.ProcedureEvent }
            .ShouldAllBe(group => group != null && group.Density == 1.0);
    }

    private static IReadOnlyList<string> JsonNames(Type record, Type propertyType) =>
        [.. CohortJson.Options.GetTypeInfo(record).Properties
            .Where(p => p.PropertyType == propertyType || Nullable.GetUnderlyingType(p.PropertyType) == propertyType)
            .Select(p => p.Name)];

    private static EffectiveModel LoadOverDefault(string patch) =>
        ModelLoader.Load([new ModelLayer("default", ModelLoader.LoadDefault().Merged), ModelLoader.ReadLayer("patch", Encoding.UTF8.GetBytes(patch))]);

    private static IReadOnlyList<ModelError> LoadOverDefaultErrors(string patch) =>
        Should.Throw<ModelValidationException>(() => LoadOverDefault(patch)).Errors;
}
