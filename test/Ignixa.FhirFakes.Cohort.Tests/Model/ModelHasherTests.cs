// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

public class ModelHasherTests
{
    [Fact]
    public void GivenSameContentDifferentKeyOrderAndWhitespace_WhenHashed_ThenEqual() =>
        Hash("""{"b":1, "a":2}""").ShouldBe(Hash("""{"a":2,"b":1}"""));

    [Fact]
    public void GivenHash_WhenRead_ThenThirtyTwoLowerHex() => Hash("""{"a":1}""").ShouldMatch("^[0-9a-f]{32}$");

    [Fact]
    public void GivenDifferentValues_WhenHashed_ThenDifferent() => Hash("""{"a":1}""").ShouldNotBe(Hash("""{"a":2}"""));

    [Theory]
    [InlineData("""{"a":1}""", """{"a":1.0}""")]
    [InlineData("""{"a":100}""", """{"a":1e2}""")]
    [InlineData("""{"a":0.1}""", """{"a":1.0E-1}""")]
    [InlineData("""{"a":0}""", """{"a":-0.0}""")]
    [InlineData("""{"a":"A"}""", """{"a":"\u0041"}""")]
    public void GivenEqualValuesWrittenDifferently_WhenHashed_ThenEqual(string left, string right) => Hash(left).ShouldBe(Hash(right));

    [Fact]
    public void GivenNestedObjectsAndArrays_WhenCanonicalized_ThenKeysSortedOrdinallyAtEveryLevelAndArraysInOrder() =>
        Canonical("""{ "b": [ {"z": 1, "Z": 2}, 0.5 ], "a": { "y": true, "x": null }, "B": "q" }""")
            .ShouldBe("""{"B":"q","a":{"x":null,"y":true},"b":[{"Z":2,"z":1},0.5]}""");

    [Theory]
    [InlineData("""{"a":1.5E+300}""", """{"a":1.5E+300}""")]
    [InlineData("""{"a":0.00001}""", """{"a":1E-05}""")]
    [InlineData("""{"a":-12345678901234567}""", """{"a":-12345678901234567}""")]
    [InlineData("""{"a":12.0}""", """{"a":12}""")]
    public void GivenNumbers_WhenCanonicalized_ThenRoundTripForm(string json, string expected) => Canonical(json).ShouldBe(expected);

    [Fact]
    public void GivenStringsNeedingEscapes_WhenCanonicalized_ThenEscapedLikeEmittedJson() =>
        Canonical("{\"k\\\"\":\"line\\nbreak \\u0001 \\\\ caf\\u00e9 <&>\"}").ShouldBe("{\"k\\\"\":\"line\\nbreak \\u0001 \\\\ café <&>\"}");

    [Fact]
    public void GivenFixedDocument_WhenHashed_ThenFrozenValue() =>

        // Manifests record this hash; any change to the canonical form or hash breaks reproduction of past runs.
        Hash("""{"modelVersion":1,"flavor":"acute-care","x":[1.5,"é",true,null]}""").ShouldBe("02fab2ea87058b447864bf6f91a3e863");

    private static string Hash(string json) => ModelHasher.Hash(JsonNode.Parse(json)!.AsObject());

    private static string Canonical(string json) => Encoding.UTF8.GetString(ModelHasher.Canonicalize(JsonNode.Parse(json)!.AsObject()));
}
