// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.Serialization.SourceNodes;
using Shouldly;
using Xunit;

namespace Ignixa.Serialization.Tests.SourceNodes;

public class JsonNodeSourceNodeChildrenTests
{
    [Theory]
    [InlineData("value*")]
    [InlineData("value**")]
    public void GivenATrailingWildcard_WhenChildrenQueried_ThenReturnsTheChildrenWhoseNamesStartWithThePrefix(string filter)
    {
        // Arrange
        ISourceNavigator observation = JsonNodeSourceNode.Create(JsonNode.Parse("""
            {
              "resourceType": "Observation",
              "status": "final",
              "valueString": "normal",
              "code": { "text": "hr" }
            }
            """));

        // Act
        IEnumerable<ISourceNavigator> children = observation.Children(filter);

        // Assert
        children.Select(c => c.Name).ShouldBe(["valueString"]);
    }
}
