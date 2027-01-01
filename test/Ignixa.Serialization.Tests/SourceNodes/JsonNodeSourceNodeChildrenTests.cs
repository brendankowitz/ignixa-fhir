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
    public async Task GivenConcurrentFirstReadersOfANestedObject_WhenChildrenQueried_ThenAllReceiveTheSameCompleteChildList()
    {
        // Arrange
        const int Readers = 8;
        const int Nodes = 200;
        // The nested object is reached but never read, so its JsonObject builds its property dictionary, and the
        // navigator its child cache, during the concurrent first reads. Many properties widen that window.
        string[] expectedNames = ["text", .. Enumerable.Range(0, 100).Select(i => $"p{i}")];
        string json = "{\"resourceType\":\"Observation\",\"code\":{\"text\":\"hr\","
            + string.Join(",", Enumerable.Range(0, 100).Select(i => $"\"p{i}\":\"v{i}\""))
            + "}}";
        var unshared = 0;
        var incomplete = 0;

        // Act
        for (int n = 0; n < Nodes; n++)
        {
            ISourceNavigator code = JsonNodeSourceNode.Create(JsonNode.Parse(json)).Children("code").Single();
            var textLists = new IEnumerable<ISourceNavigator>[Readers];
            var names = new string[Readers][];
            using var start = new Barrier(Readers);
            // One dedicated thread per reader, so the barrier cannot wait on the thread pool. An exception a reader
            // throws fails the test through WhenAll instead of terminating the test host.
            Task[] readers = Enumerable.Range(0, Readers)
                .Select(i => Task.Factory.StartNew(
                    () =>
                    {
                        start.SignalAndWait();
                        textLists[i] = code.Children("text");
                        names[i] = code.Children().Select(c => c.Name).ToArray();
                    },
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default))
                .ToArray();
            await Task.WhenAll(readers);

            IEnumerable<ISourceNavigator> published = code.Children("text");
            unshared += textLists.Count(list => !ReferenceEquals(list, published));
            incomplete += names.Count(readerNames => !readerNames.SequenceEqual(expectedNames));
        }

        // Assert
        unshared.ShouldBe(0);
        incomplete.ShouldBe(0);
    }
}
