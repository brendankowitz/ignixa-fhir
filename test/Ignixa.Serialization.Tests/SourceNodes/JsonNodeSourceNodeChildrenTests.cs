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

    [Fact]
    public void GivenConcurrentFirstReaders_WhenChildrenQueried_ThenAllReceiveTheSameChildList()
    {
        // Arrange
        const int Readers = 8;
        const int Nodes = 200;
        // Many properties widen the window in which first readers build the child cache at the same time.
        string json = "{\"resourceType\":\"Observation\",\"status\":\"final\","
            + string.Join(",", Enumerable.Range(0, 100).Select(i => $"\"p{i}\":\"v{i}\""))
            + "}";
        var unshared = 0;

        // Act
        for (int n = 0; n < Nodes; n++)
        {
            ISourceNavigator node = JsonNodeSourceNode.Create(JsonNode.Parse(json));
            var lists = new IEnumerable<ISourceNavigator>[Readers];
            using var start = new Barrier(Readers);
            Thread[] threads = Enumerable.Range(0, Readers)
                .Select(i => new Thread(() =>
                {
                    start.SignalAndWait();
                    lists[i] = node.Children("status");
                }))
                .ToArray();
            Array.ForEach(threads, t => t.Start());
            Array.ForEach(threads, t => t.Join());

            IEnumerable<ISourceNavigator> published = node.Children("status");
            unshared += lists.Count(list => !ReferenceEquals(list, published));
        }

        // Assert
        unshared.ShouldBe(0);
    }
}
