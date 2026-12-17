// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Operations;

public class ShardManifestJsonTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    // ShouldBeEquivalentTo compares concrete types, so the fixture uses the collection types Parse returns.
    private static readonly ShardManifest M = new(
        ShardIndex: 1,
        FirstPatient: 3,
        EndPatient: 5,
        Kinds: Sorted(("LabObservation", new KindTotals(3, 300)), ("Patient", new KindTotals(2, 100))),
        Parts: new PartRecord[]
        {
            new("Patient", "Patient/patient/s000001-p0000.ndjson", 100, 2, Sha),
            new("LabObservation", "Observation/lab-observation/s000001-p0000.ndjson", 300, 3, Sha),
        },
        FaultCounts: Sorted(("UnitVariant", 4L)),
        ModelHash: "00112233445566778899aabbccddeeff",
        EngineVersion: 1,
        Seed: ulong.MaxValue,
        Truncations: 0,
        Compressed: false);

    private const string PinnedJson = """
        {
          "shardIndex": 1,
          "firstPatient": 3,
          "endPatient": 5,
          "engineVersion": 1,
          "modelHash": "00112233445566778899aabbccddeeff",
          "seed": 18446744073709551615,
          "compressed": false,
          "truncations": 0,
          "kinds": {
            "LabObservation": {
              "resources": 3,
              "bytes": 300
            },
            "Patient": {
              "resources": 2,
              "bytes": 100
            }
          },
          "faultCounts": {
            "UnitVariant": 4
          },
          "parts": [
            {
              "kind": "Patient",
              "path": "Patient/patient/s000001-p0000.ndjson",
              "bytes": 100,
              "resources": 2,
              "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
            },
            {
              "kind": "LabObservation",
              "path": "Observation/lab-observation/s000001-p0000.ndjson",
              "bytes": 300,
              "resources": 3,
              "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
            }
          ]
        }

        """;

    [Fact]
    public void GivenManifest_WhenRoundTripped_ThenEqual() => ShardManifestJson.Parse(ShardManifestJson.Serialize(M)).ShouldBeEquivalentTo(M);

    [Fact]
    public void GivenManifest_WhenSerialized_ThenPinnedUtf8WithLfAndTrailingNewline() =>
        Encoding.UTF8.GetString(ShardManifestJson.Serialize(M)).ShouldBe(PinnedJson.ReplaceLineEndings("\n"));

    [Fact]
    public void GivenDictionariesInAnyInsertionOrder_WhenSerialized_ThenSameBytes()
    {
        // Arrange
        var reordered = M with
        {
            Kinds = new Dictionary<string, KindTotals> { ["Patient"] = new(2, 100), ["LabObservation"] = new(3, 300) },
            FaultCounts = new Dictionary<string, long> { ["UnitVariant"] = 4 },
        };

        // Act / Assert
        ShardManifestJson.Serialize(reordered).ShouldBe(ShardManifestJson.Serialize(M));
    }

    [Fact]
    public void GivenParsedManifest_WhenDictionariesEnumerated_ThenOrdinalKeyOrder() =>
        ShardManifestJson.Parse(ShardManifestJson.Serialize(M)).Kinds.Keys.ShouldBe(["LabObservation", "Patient"]);

    [Theory]
    [InlineData("\"shardIndex\": 1,", "\"shardIndex\": 1, \"extra\": 1,")]
    [InlineData("\"shardIndex\": 1,", "")]
    [InlineData("\"truncations\": 0,", "\"truncations\": 0, \"truncations\": 0,")]
    [InlineData("\"resources\": 3,", "\"resources\": 3, \"other\": 3,")]
    [InlineData("\"sha256\": \"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\"\n    },", "\"sha256\": \"x\"\n    },")]
    [InlineData("\"kind\": \"Patient\",", "\"kind\": \"Doctor\",")]
    [InlineData("\"LabObservation\": {", "\"labObservation\": {")]
    [InlineData("\"firstPatient\": 3,", "\"firstPatient\": 6,")]
    [InlineData("\"firstPatient\": 3,", "\"firstPatient\": -1,")]
    [InlineData("\"bytes\": 300\n", "\"bytes\": -300\n")]
    [InlineData("\"seed\": 18446744073709551615,", "\"seed\": \"42\",")]
    [InlineData("\"compressed\": false,", "\"compressed\": 0,")]
    [InlineData("\"engineVersion\": 1,", "\"engineVersion\": 1.5,")]
    [InlineData("\"modelHash\": \"00112233445566778899aabbccddeeff\",", "\"modelHash\": \"\",")]
    [InlineData("\"faultCounts\": {", "\"faultCounts\": null, \"x\": {")]
    [InlineData("\"UnitVariant\": 4", "\"unit-variant\": 4")]
    [InlineData("\"UnitVariant\": 4", "\"UnitVariant\": -4")]
    [InlineData("\"parts\": [", "\"parts\": {\"a\": [")]
    public void GivenInvalidManifest_WhenParsed_ThenFormatException(string find, string replace)
    {
        // Arrange
        string valid = Encoding.UTF8.GetString(ShardManifestJson.Serialize(M));
        valid.ShouldContain(find);
        byte[] invalid = Encoding.UTF8.GetBytes(valid.Replace(find, replace, StringComparison.Ordinal));

        // Act / Assert
        Should.Throw<FormatException>(() => ShardManifestJson.Parse(invalid));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{")]
    [InlineData("null")]
    public void GivenNotAManifestDocument_WhenParsed_ThenFormatException(string json) =>
        Should.Throw<FormatException>(() => ShardManifestJson.Parse(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void GivenTrailingContent_WhenParsed_ThenFormatException() =>
        Should.Throw<FormatException>(() => ShardManifestJson.Parse([.. ShardManifestJson.Serialize(M), .. "{}"u8]));

    private static SortedDictionary<string, T> Sorted<T>(params (string Key, T Value)[] entries)
    {
        var sorted = new SortedDictionary<string, T>(StringComparer.Ordinal);
        foreach ((string key, T value) in entries)
        {
            sorted.Add(key, value);
        }

        return sorted;
    }
}
