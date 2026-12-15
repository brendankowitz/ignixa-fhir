// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Determinism;
using Ignixa.FhirFakes.Generation;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Determinism;

public class ContentIdsTests
{
    private const ulong Domain = 0x62756E646C656964UL;

    public static TheoryData<string, string> Bundles => new()
    {
        { "Bundle/transaction", "[]" },
        { "Bundle/transaction", """[{"resourceType":"Patient","id":"p-1","name":[{"family":"Smith"}]}]""" },
        { "Bundle/batch", """[{"resourceType":"Patient","id":"p-1"},null,{"resourceType":"Observation","id":"o-1","valueQuantity":{"value":7.10,"unit":"mmol/L"}}]""" },
        { "Bundle/transaction", """[{"resourceType":"Patient","id":"p-ü","name":[{"family":"Müller","given":["José","محمد","李"]}],"text":"emoji 😀 and \u200B zero width"}]""" },
        { "Bundle/transaction", """[{"resourceType":"Patient","id":"p-2","text":"quote \" backslash \\ tab \t newline \n control \u0001 <script>&'"}]""" },
        { "Bundle/collection", """[1,"two",true,null,{"nested":{"deep":[1.5e10,-0,"\u001F"]}}]""" },
        { "Bündle/ünïcode", """[{"a":"b"}]""" },
    };

    [Theory]
    [MemberData(nameof(Bundles))]
    public void GivenBundle_WhenDerived_ThenIdEqualsTheJoinedStringReference(string containerType, string membersJson)
    {
        // Arrange
        JsonNode?[] members = [.. JsonNode.Parse(membersJson)!.AsArray().Select(member => member?.DeepClone())];

        // Act
        string id = ContentIds.Derive(containerType, members);

        // Assert
        id.ShouldBe(Reference(containerType, members));
    }

    [Fact]
    public void GivenMembersLargerThanTheRetainedBuffer_WhenDerivedRepeatedly_ThenEachIdEqualsTheReference()
    {
        // Arrange
        var small = new JsonArray(JsonValue.Create("small"));
        var large = new JsonArray(JsonValue.Create(new string('x', 2 * 1024 * 1024)));

        // Act / Assert
        ContentIds.Derive("Bundle/batch", large).ShouldBe(Reference("Bundle/batch", large));
        ContentIds.Derive("Bundle/batch", small).ShouldBe(Reference("Bundle/batch", small));
        ContentIds.Derive("Bundle/batch", small).ShouldBe(Reference("Bundle/batch", small));
    }

    [Fact]
    public void GivenKnownBundle_WhenDerived_ThenIdIsPinned() =>
        ContentIds.Derive("Bundle/transaction", [JsonNode.Parse("""{"resourceType":"Patient","id":"p-1","name":[{"family":"Müller"}]}""")])
            .ShouldBe("a3b26d13-dc41-816d-a52a-c2ef8300ea07");

    // The original derivation: every member serialized to a string, joined, then hashed as UTF-8.
    private static string Reference(string containerType, IEnumerable<JsonNode?> members)
    {
        string key = string.Join('\u001F', members.Select(member => member?.ToJsonString() ?? "null").Prepend(containerType));
        return DeterministicIds.FormatUuidV8(StableHash.Hash128(Encoding.UTF8.GetBytes(key), Domain));
    }
}
