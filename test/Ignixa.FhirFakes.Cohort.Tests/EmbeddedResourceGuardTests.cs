// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests;

/// <summary>
/// The library ships exactly its authored resources: the default model, its schema, the sources documents and the
/// overlays. No other resource may be embedded, and every <c>support</c> record in a shipped model JSON must have the
/// authored shape (an authored basis, which the default model must state, a note, zero patients and observations, and the <c>verify</c> thresholds): anything
/// else, such as the per-cell counts, censuses or a learned basis <c>learn</c> writes, is reported, so a model learned
/// from a corpus can never ship by being dropped into <c>Resources\</c>.
/// </summary>
public class EmbeddedResourceGuardTests
{
    private const string Prefix = "Ignixa.FhirFakes.Cohort.Resources.";
    private const string SchemaResource = Prefix + "cohort-model.schema.json";

    private static readonly string[] ApprovedResources =
    [
        Prefix + "default-model.json",
        Prefix + "default-model.sources.md",
        SchemaResource,
        Prefix + "overlays.sources.md",
        Prefix + "overlays.icu-heavy.json",
        Prefix + "overlays.older-adult-renal.json",
        Prefix + "overlays.septic-icu.json",
    ];

    // The thresholds an authored model may set under support.verification.
    private static readonly string[] VerificationKeys =
    [
        "quantiles", "counts", "shares", "weights", "distinctPickWeights", "correlation", "baselines", "faultRates", "z",
        "unresolvedReferences", "unclassifiedRecords", "r4Errors",
    ];

    [Fact]
    public void GivenLibraryAssembly_WhenManifestResourcesListed_ThenExactlyTheApprovedSet() =>
        Inventory(typeof(CohortInfo).Assembly.GetManifestResourceNames()).ShouldBeEmpty();

    [Fact]
    public void GivenShippedModelJson_WhenRead_ThenEverySupportRecordHasTheAuthoredShape()
    {
        // Arrange
        string[] models = [.. typeof(CohortInfo).Assembly.GetManifestResourceNames().Where(name => name.EndsWith(".json", StringComparison.Ordinal) && name != SchemaResource)];

        // Act
        List<string> found = [.. models.SelectMany(name => LearnerMetadata(JsonNode.Parse(Read(name))!, name))];

        // Assert
        models.Length.ShouldBe(4);
        found.ShouldBeEmpty();
        StatesABasis(JsonNode.Parse(Read(Prefix + "default-model.json"))!).ShouldBeTrue("the default model says what it is based on");
    }

    [Theory]
    [InlineData("""{"modelVersion":1}""")]
    [InlineData("""{"support":null}""")]
    [InlineData("""{"support":{"note":"n","patients":0}}""")]
    [InlineData("""{"support":{"basis":null}}""")]
    public void GivenAModelWithoutASupportBasis_WhenChecked_ThenItStatesNone(string json) =>
        StatesABasis(JsonNode.Parse(json)!).ShouldBeFalse();

    [Fact]
    public void GivenAnExtraOrAMissingResource_WhenInventoried_ThenBothAreReported()
    {
        // Arrange
        string[] names = [.. ApprovedResources.Skip(1), Prefix + "learned-model.json"];

        // Act
        List<string> problems = [.. Inventory(names)];

        // Assert
        problems.ShouldBe([$"unapproved: {Prefix}learned-model.json", $"missing: {ApprovedResources[0]}"], ignoreOrder: true);
    }

    [Theory]
    [InlineData("""{"support":{"basis":"learned"}}""", "$.support.basis")]
    [InlineData("""{"support":{"basis":"Learned","patients":0}}""", "$.support.basis")]
    [InlineData("""{"support":{"basis":"authored","patients":100}}""", "$.support.patients")]
    [InlineData("""{"support":{"items":{"patients":0,"records":40,"suppressedCells":0}}}""", "$.support.items")]
    [InlineData("""{"support":{"references":{"Observation.subject":{"total":3,"resolved":3}}}}""", "$.support.references")]
    [InlineData("""{"patch":{"support":{"minPatientsPerCell":5}}}""", "$.patch.support.minPatientsPerCell")]
    [InlineData("""{"support":{"basis":"authored","items":{"recordsWithoutValue":3}}}""", "$.support.items")]
    [InlineData("""{"support":{"verification":{"z":3,"recordsWithoutValue":3}}}""", "$.support.verification.recordsWithoutValue")]
    [InlineData("""{"support":{"observations":12}}""", "$.support.observations")]
    public void GivenSyntheticLearnedMetadata_WhenChecked_ThenReported(string json, string expectedPath) =>
        LearnerMetadata(JsonNode.Parse(json)!, "synthetic").ShouldContain($"synthetic: {expectedPath}");

    [Fact]
    public void GivenAuthoredSupport_WhenChecked_ThenNothingReported() =>
        LearnerMetadata(JsonNode.Parse("""{"support":{"basis":"authored","note":"n","patients":0,"observations":0,"verification":{"z":3}}}""")!, "synthetic")
            .ShouldBeEmpty();

    [Fact]
    public void GivenCohortResourceFiles_WhenRead_ThenNoneHoldsAControlCharacterBesideTabAndLineBreaks()
    {
        // Arrange
        string directory = Path.Combine(RepoRoot.Find(), "src", "Core", "Ignixa.FhirFakes.Cohort", "Resources");
        string[] files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories);

        // Act
        List<string> found = [.. files.SelectMany(file => ControlCharacters(Path.GetRelativePath(directory, file), File.ReadAllText(file)))];

        // Assert
        files.Length.ShouldBe(ApprovedResources.Length);
        found.ShouldBeEmpty();
    }

    [Fact]
    public void GivenTextWithAFormFeed_WhenChecked_ThenItsLineIsReported() =>
        ControlCharacters("synthetic.md", "line one\r\n(docs page \fixture.md)\n").ShouldBe(["synthetic.md: line 2, U+000C"]);

    // Every character below U+0020 other than tab, carriage return and line feed, with its line.
    private static IEnumerable<string> ControlCharacters(string name, string text)
    {
        int line = 1;
        foreach (char c in text)
        {
            if (c == '\n')
            {
                line++;
            }
            else if (char.IsControl(c) && c is not '\t' and not '\r')
            {
                yield return $"{name}: line {line}, U+{(int)c:X4}";
            }
        }
    }

    private static IEnumerable<string> Inventory(IEnumerable<string> names)
    {
        HashSet<string> present = [.. names];
        return present.Except(ApprovedResources).Order(StringComparer.Ordinal).Select(name => $"unapproved: {name}")
            .Concat(ApprovedResources.Except(present).Select(name => $"missing: {name}"));
    }

    // Every support record (at any depth, so an overlay's patch is covered) is checked for the learner's markers.
    private static IEnumerable<string> LearnerMetadata(JsonNode node, string source, string path = "$")
    {
        if (node is JsonArray array)
        {
            return array.SelectMany((item, index) => item is null ? [] : LearnerMetadata(item, source, $"{path}[{index}]"));
        }

        if (node is not JsonObject json)
        {
            return [];
        }

        List<string> found = [];
        foreach ((string key, JsonNode? value) in json)
        {
            if (value is null)
            {
                continue;
            }

            string child = $"{path}.{key}";
            found.AddRange(key == "support" && value is JsonObject support ? SupportMarkers(support, source, child) : LearnerMetadata(value, source, child));
        }

        return found;
    }

    // LearnerMetadata reports a basis that is not authored; this one that is missing.
    private static bool StatesABasis(JsonNode model) => model["support"]?["basis"] is not null;

    // An allowlist of the authored support shape: every other key, value or type is reported.
    private static IEnumerable<string> SupportMarkers(JsonObject support, string source, string path)
    {
        foreach ((string key, JsonNode? value) in support)
        {
            string child = $"{path}.{key}";
            bool authored = key switch
            {
                "basis" => value is JsonValue basis && basis.TryGetValue(out string? text) && text.StartsWith("authored", StringComparison.Ordinal),
                "note" => value is JsonValue note && note.TryGetValue(out string? _),
                "patients" or "observations" => value is JsonValue count && count.TryGetValue(out double number) && number == 0,
                "verification" => value is JsonObject,
                _ => false,
            };

            if (!authored)
            {
                yield return $"{source}: {child}";
            }
            else if (value is JsonObject verification)
            {
                foreach ((string threshold, JsonNode? limit) in verification)
                {
                    if (!VerificationKeys.Contains(threshold, StringComparer.Ordinal) || limit is not JsonValue number || !number.TryGetValue(out double _))
                    {
                        yield return $"{source}: {child}.{threshold}";
                    }
                }
            }
        }
    }

    private static string Read(string name)
    {
        using Stream stream = typeof(CohortInfo).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
