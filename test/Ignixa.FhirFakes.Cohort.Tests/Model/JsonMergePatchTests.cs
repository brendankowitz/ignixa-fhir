// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

public class JsonMergePatchTests
{
    [Fact]
    public void GivenNullInPatch_WhenMerged_ThenKeyDeleted() =>
        Merge("""{"a":{"b":1,"c":2}}""", """{"a":{"b":null,"d":3}}""").ShouldBe("""{"a":{"c":2,"d":3}}""");

    [Fact]
    public void GivenArrayInPatch_WhenMerged_ThenReplacedWholesale() =>
        Merge("""{"a":[1,2]}""", """{"a":[3]}""").ShouldBe("""{"a":[3]}""");

    [Fact]
    public void GivenObjectPatchOverScalar_WhenMerged_ThenObjectWithoutNulls() =>
        Merge("""{"a":1}""", """{"a":{"b":null,"c":{"d":null}}}""").ShouldBe("""{"a":{"c":{}}}""");

    [Fact]
    public void GivenScalarPatchOverObject_WhenMerged_ThenReplaced() =>
        Merge("""{"a":{"b":1}}""", """{"a":"x"}""").ShouldBe("""{"a":"x"}""");

    [Fact]
    public void GivenNullsInsideArray_WhenMerged_ThenKeptVerbatim() =>
        Merge("""{}""", """{"a":[{"b":null},null]}""").ShouldBe("""{"a":[{"b":null},null]}""");

    [Fact]
    public void GivenEmptyPatch_WhenMerged_ThenTargetUnchanged() =>
        Merge("""{"a":{"b":[1]},"c":"d"}""", """{}""").ShouldBe("""{"a":{"b":[1]},"c":"d"}""");

    [Fact]
    public void GivenInputs_WhenMergedAndResultMutated_ThenInputsUnchanged()
    {
        // Arrange
        JsonObject target = Parse("""{"a":{"b":1}}""");
        JsonObject patch = Parse("""{"a":{"c":[1]}}""");

        // Act
        JsonObject result = JsonMergePatch.Apply(target, patch);
        result["a"]!["b"] = 99;
        result["a"]!["c"]!.AsArray().Add(2);

        // Assert
        target.ToJsonString().ShouldBe("""{"a":{"b":1}}""");
        patch.ToJsonString().ShouldBe("""{"a":{"c":[1]}}""");
    }

    private static string Merge(string target, string patch) => JsonMergePatch.Apply(Parse(target), Parse(patch)).ToJsonString();

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();
}
