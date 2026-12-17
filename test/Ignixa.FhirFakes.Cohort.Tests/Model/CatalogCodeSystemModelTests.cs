// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

/// <summary>
/// Every code-keyed catalog entry may name the code system its code belongs to (<c>system</c>, an absolute URI); without
/// one the engine writes the catalog's standard system, so a model without systems is unchanged.
/// </summary>
public class CatalogCodeSystemModelTests
{
    private const string SchemaResource = "Ignixa.FhirFakes.Cohort.Resources.cohort-model.schema.json";
    private const string SystemPrefix = "http://example.org/fhir/CodeSystem/local-";

    // Every catalog keyed by a code (compounds are keyed by an authored name and carry no code of their own).
    public static TheoryData<string> CodeKeyedCatalogs() => [.. CodeKeyedCatalogNames()];

    [Fact]
    public void GivenASystemOnAnEntryOfEveryCodeKeyedCatalog_WhenLoaded_ThenTheEntryCarriesItAndTheModelMatchesTheSchema()
    {
        // Arrange
        var items = new JsonObject();
        foreach (string catalog in CodeKeyedCatalogNames())
        {
            items[catalog] = new JsonObject { [FirstCode(catalog)] = new JsonObject { ["system"] = SystemPrefix + catalog } };
        }

        // Act
        EffectiveModel model = LoadOverDefault(new JsonObject { ["items"] = items }.ToJsonString());

        // Assert
        foreach (string catalog in CodeKeyedCatalogNames())
        {
            string code = FirstCode(catalog);
            SystemOf(model.Model.Items, catalog, code).ShouldBe(SystemPrefix + catalog, catalog);
            Codes(model.Model.Items, catalog).Where(other => other != code).ShouldAllBe(other => SystemOf(model.Model.Items, catalog, other) == null, catalog);
        }

        SchemaSubsetValidator.Validate(Schema(), model.Merged).ShouldBeEmpty();
    }

    [Theory]
    [MemberData(nameof(CodeKeyedCatalogs))]
    public void GivenAnEmptySystem_WhenLoaded_ThenErrorAtItsSystem(string catalog) =>
        SystemErrors(catalog, string.Empty).ShouldBe([SystemPath(catalog)]);

    [Theory]
    [InlineData("local-a")]
    [InlineData("urn")]
    [InlineData("file:///codes/local-a")]
    public void GivenASystemThatIsNotAnAbsoluteUri_WhenLoaded_ThenErrorAtItsSystem(string system) =>
        SystemErrors("diagnosis", system).ShouldBe([SystemPath("diagnosis")]);

    [Fact]
    public void GivenTheModelsLocalCodeSystemAsAnEntrysSystem_WhenLoaded_ThenErrorAtItsSystem()
    {
        // Arrange: the engine writes code-system fallbacks in the local code system, so an entry coded in it would read as one.
        string local = ModelLoader.LoadDefault().Model.Canonicals["localCodeSystem"];

        // Act
        IReadOnlyList<ModelError> errors = Should.Throw<ModelValidationException>(() => LoadOverDefault(SystemPatch("lab", local))).Errors;

        // Assert
        errors.Select(error => error.JsonPath).ShouldBe([SystemPath("lab")]);
        errors[0].Message.ShouldContain("localCodeSystem");
    }

    [Fact]
    public void GivenAnEmptySystem_WhenValidatedAgainstTheSchema_ThenRejected()
    {
        // Arrange
        JsonObject merged = ModelLoader.LoadDefault().Merged;
        merged["items"]!["diagnosis"]![FirstCode("diagnosis")]!["system"] = string.Empty;

        // Act / Assert
        SchemaSubsetValidator.Validate(Schema(), merged).ShouldNotBeEmpty();
    }

    [Fact]
    public void GivenEveryCatalogEntryType_WhenSchemaRead_ThenItsPropertiesEqualTheRecordMembers()
    {
        // Arrange
        JsonObject definitions = Schema()["$defs"]!.AsObject();
        (Type Type, string Definition)[] entries =
        [
            (typeof(ItemSpec), "itemSpec"),
            (typeof(CodedItemSpec), "codedItemSpec"),
            (typeof(DrugSpec), "drugSpec"),
            (typeof(CompoundSpec), "compoundSpec"),
            (typeof(MicroTestSpec), "microTestSpec"),
            (typeof(AntibioticSpec), "antibioticSpec"),
        ];

        // Act / Assert
        foreach ((Type type, string definition) in entries)
        {
            definitions[definition]!["properties"]!.AsObject().Select(property => property.Key)
                .ShouldBe(CohortJson.Options.GetTypeInfo(type).Properties.Select(property => property.Name), ignoreOrder: true, customMessage: definition);
        }
    }

    private static IEnumerable<string> CodeKeyedCatalogNames() =>
        CohortJson.Options.GetTypeInfo(typeof(ItemsSection)).Properties
            .Where(property => property.PropertyType != typeof(IReadOnlyDictionary<string, CompoundSpec>))
            .Select(property => property.Name);

    private static string FirstCode(string catalog) =>
        ModelLoader.LoadDefault().Merged["items"]![catalog]!.AsObject().Select(entry => entry.Key).Order(StringComparer.Ordinal).First();

    private static IEnumerable<string> Codes(ItemsSection items, string catalog) => Systems(items, catalog).Keys;

    private static string? SystemOf(ItemsSection items, string catalog, string code) => Systems(items, catalog)[code];

    // The catalog's codes with the system each entry names, through the typed model.
    private static Dictionary<string, string?> Systems(ItemsSection items, string catalog) => catalog switch
    {
        "drug" => items.Drug.ToDictionary(entry => entry.Key, entry => entry.Value.System),
        "microTest" => items.MicroTest.ToDictionary(entry => entry.Key, entry => entry.Value.System),
        "antibiotic" => items.Antibiotic.ToDictionary(entry => entry.Key, entry => entry.Value.System),
        _ => items.MeasuredCatalogs().Where(entry => entry.Name == catalog).SelectMany(entry => entry.Catalog.Select(item => (item.Key, item.Value.System)))
            .Concat(items.CodedCatalogs().Where(entry => entry.Name == catalog).SelectMany(entry => entry.Catalog.Select(item => (item.Key, item.Value.System))))
            .ToDictionary(entry => entry.Key, entry => entry.System),
    };

    private static string SystemPatch(string catalog, string system) =>
        new JsonObject { ["items"] = new JsonObject { [catalog] = new JsonObject { [FirstCode(catalog)] = new JsonObject { ["system"] = system } } } }.ToJsonString();

    private static string SystemPath(string catalog) => $"{ModelPath.Property(ModelPath.Property("$.items", catalog), FirstCode(catalog))}.system";

    private static IEnumerable<string> SystemErrors(string catalog, string system) =>
        Should.Throw<ModelValidationException>(() => LoadOverDefault(SystemPatch(catalog, system))).Errors.Select(error => error.JsonPath);

    private static EffectiveModel LoadOverDefault(string patch) =>
        ModelLoader.Load([new ModelLayer("default", ModelLoader.LoadDefault().Merged), ModelLoader.ReadLayer("patch", Encoding.UTF8.GetBytes(patch))]);

    private static JsonObject Schema()
    {
        using Stream stream = typeof(CohortInfo).Assembly.GetManifestResourceStream(SchemaResource)
            ?? throw new InvalidOperationException($"Embedded resource {SchemaResource} is missing.");
        return JsonNode.Parse(stream)!.AsObject();
    }
}
