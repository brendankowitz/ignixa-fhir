// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

public class ModelSchemaTests
{
    private const string SchemaResource = "Ignixa.FhirFakes.Cohort.Resources.cohort-model.schema.json";

    [Fact]
    public void GivenSchema_WhenTopLevelPropertiesRead_ThenEqualModelSections() =>
        SchemaTopLevel().ShouldBe(ModelSectionNames(), ignoreOrder: true);

    [Fact]
    public void GivenSchema_WhenRead_ThenDraft202012ClosedObjectRequiringVersionAndFlavor()
    {
        // Act
        JsonObject schema = Schema();

        // Assert
        schema["$schema"]!.GetValue<string>().ShouldBe("https://json-schema.org/draft/2020-12/schema");
        schema["additionalProperties"]!.GetValue<bool>().ShouldBeFalse();
        schema["required"]!.AsArray().Select(n => n!.GetValue<string>()).ShouldBe(["modelVersion", "flavor", "population", "timeline", "topology"], ignoreOrder: true);
    }

    [Fact]
    public void GivenSchema_WhenRecordSectionsRead_ThenTheirPropertiesEqualRecordMembers()
    {
        // Arrange
        JsonObject schema = Schema();

        // Act / Assert
        foreach (JsonPropertyInfo section in Properties(typeof(CohortModel)))
        {
            JsonTypeInfo sectionInfo = CohortJson.Options.GetTypeInfo(section.PropertyType);
            if (sectionInfo.Kind != JsonTypeInfoKind.Object)
            {
                continue;
            }

            JsonObject sectionSchema = Resolve(schema, schema["properties"]![section.Name]!.AsObject());
            sectionSchema["properties"]!.AsObject().Select(p => p.Key)
                .ShouldBe(Properties(section.PropertyType).Select(p => p.Name), ignoreOrder: true, customMessage: section.Name);
        }
    }

    [Fact]
    public void GivenDefaultModel_WhenTopLevelKeysRead_ThenAllDeclaredInSchema() =>
        ModelLoader.LoadDefault().Merged.Select(p => p.Key).ShouldBeSubsetOf(SchemaTopLevel());

    private static IReadOnlyList<string> SchemaTopLevel() => [.. Schema()["properties"]!.AsObject().Select(p => p.Key)];

    private static IReadOnlyList<string> ModelSectionNames() => [.. Properties(typeof(CohortModel)).Select(p => p.Name)];

    private static IEnumerable<JsonPropertyInfo> Properties(Type type) => CohortJson.Options.GetTypeInfo(type).Properties;

    private static JsonObject Resolve(JsonObject schema, JsonObject node) =>
        node["$ref"] is { } reference ? schema["$defs"]![reference.GetValue<string>()["#/$defs/".Length..]]!.AsObject() : node;

    private static JsonObject Schema()
    {
        using Stream stream = typeof(CohortInfo).Assembly.GetManifestResourceStream(SchemaResource)
            ?? throw new InvalidOperationException($"Embedded resource {SchemaResource} is missing.");
        return JsonNode.Parse(stream)!.AsObject();
    }
}
