// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Operations;

public class ImportManifestBuilderTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static readonly PartRecord PatientPart = new("Patient", "Patient/patient/s000000-p0000.ndjson", 100, 2, Sha);
    private static readonly PartRecord LabPart0 = new("LabObservation", "Observation/lab-observation/s000000-p0000.ndjson", 300, 3, Sha);
    private static readonly PartRecord LabPart1 = new("LabObservation", "Observation/lab-observation/s000000-p0001.ndjson", 300, 3, Sha);

    private static readonly ShardManifest Compressed = Manifest(0, compressed: true, PatientPart with { Path = PatientPart.Path + ".gz" });
    private static readonly ShardManifest OnlyPatientParts = Manifest(0, compressed: false, PatientPart);
    private static readonly ShardManifest Empty = Manifest(0, compressed: false);

    [Fact]
    public void GivenCompressedManifest_WhenImportManifestBuilt_ThenInvalidOperation() =>
        Should.Throw<InvalidOperationException>(() => ImportManifestBuilder.Build([Compressed], "file:///run"));

    [Fact]
    public void GivenKindWithNoParts_WhenBuilt_ThenNoInputForKind() =>
        Inputs(ImportManifestBuilder.Build([OnlyPatientParts], "p")).ShouldAllBe(i => i.Type == "Patient");

    [Fact]
    public void GivenZeroParts_WhenBuilt_ThenNoInputArray() =>
        ImportManifestBuilder.Build([Empty], "p")["parameter"]!.AsArray().ShouldNotContain(p => p!["name"]!.GetValue<string>() == "input");

    [Fact]
    public void GivenNoManifests_WhenBuilt_ThenNoInput() =>
        Inputs(ImportManifestBuilder.Build([], "p")).ShouldBeEmpty();

    [Fact]
    public void GivenOneManifest_WhenBuilt_ThenPinnedParametersResource()
    {
        // Act
        JsonObject manifest = ImportManifestBuilder.Build([Manifest(0, compressed: false, PatientPart, LabPart0)], "file:///runs/a");

        // Assert
        manifest.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).ShouldBe(
            """
            {"resourceType":"Parameters","parameter":[{"name":"inputFormat","valueCode":"application/fhir+ndjson"},{"name":"mode","valueCode":"IncrementalLoad"},{"name":"input","part":[{"name":"type","valueCode":"Patient"},{"name":"url","valueUri":"file:///runs/a/Patient/patient/s000000-p0000.ndjson"}]},{"name":"input","part":[{"name":"type","valueCode":"Observation"},{"name":"url","valueUri":"file:///runs/a/Observation/lab-observation/s000000-p0000.ndjson"}]}]}
            """);
    }

    [Fact]
    public void GivenManifestsOutOfShardOrder_WhenBuilt_ThenInputsInShardThenPartOrder()
    {
        // Arrange
        ShardManifest shard0 = Manifest(0, compressed: false, PatientPart, LabPart0, LabPart1);
        ShardManifest shard1 = Manifest(1, compressed: false, PatientPart with { Path = "Patient/patient/s000001-p0000.ndjson" });

        // Act
        JsonObject manifest = ImportManifestBuilder.Build([shard1, shard0], "p");

        // Assert
        Inputs(manifest).Select(i => i.Url).ShouldBe(
        [
            "p/Patient/patient/s000000-p0000.ndjson",
            "p/Observation/lab-observation/s000000-p0000.ndjson",
            "p/Observation/lab-observation/s000000-p0001.ndjson",
            "p/Patient/patient/s000001-p0000.ndjson",
        ]);
    }

    [Theory]
    [InlineData("https://host/c", "https://host/c/Patient/patient/s000000-p0000.ndjson")]
    [InlineData("https://host/c/", "https://host/c/Patient/patient/s000000-p0000.ndjson")]
    [InlineData("https://host/c//", "https://host/c/Patient/patient/s000000-p0000.ndjson")]
    public void GivenPrefixWithOrWithoutTrailingSlash_WhenBuilt_ThenJoinedWithExactlyOneSlash(string prefix, string expected) =>
        Inputs(ImportManifestBuilder.Build([OnlyPatientParts], prefix)).Single().Url.ShouldBe(expected);

    [Fact]
    public void GivenRepeatedShardIndex_WhenBuilt_ThenArgumentException() =>
        Should.Throw<ArgumentException>(() => ImportManifestBuilder.Build([OnlyPatientParts, OnlyPatientParts], "p"));

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    public void GivenEmptyPrefix_WhenBuilt_ThenArgumentException(string prefix) =>
        Should.Throw<ArgumentException>(() => ImportManifestBuilder.Build([OnlyPatientParts], prefix));

    private static ShardManifest Manifest(int shard, bool compressed, params PartRecord[] parts) => new(
        ShardIndex: shard,
        FirstPatient: shard,
        EndPatient: shard + 1,
        Kinds: new SortedDictionary<string, KindTotals>(StringComparer.Ordinal),
        Parts: parts,
        FaultCounts: new SortedDictionary<string, long>(StringComparer.Ordinal),
        ModelHash: "00112233445566778899aabbccddeeff",
        EngineVersion: 1,
        Seed: 42,
        Truncations: 0,
        Compressed: compressed);

    private static List<(string Type, string Url)> Inputs(JsonObject manifest) =>
        manifest["parameter"]!.AsArray()
            .Where(p => p!["name"]!.GetValue<string>() == "input")
            .Select(p => p!["part"]!.AsArray())
            .Select(part => (
                Type: part.Single(x => x!["name"]!.GetValue<string>() == "type")!["valueCode"]!.GetValue<string>(),
                Url: part.Single(x => x!["name"]!.GetValue<string>() == "url")!["valueUri"]!.GetValue<string>()))
            .ToList();
}
