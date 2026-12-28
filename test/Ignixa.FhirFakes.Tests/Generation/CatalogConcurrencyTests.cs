// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Reflection;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.Predefined;
using Ignixa.Serialization;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Generation;

/// <summary>
/// Catalog invocations carry their seed, clock and identity in async-local state, so concurrent and nested invocations
/// must never see each other's options.
/// </summary>
public class CatalogConcurrencyTests
{
    private static readonly IFhirSchemaProvider Schema = new R4CoreSchemaProvider();
    private static readonly TimeSpan BarrierTimeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task GivenParallelInvocationsWithDistinctSeedsAndClocks_WhenFactoriesOverlap_ThenEachEqualsItsSerialBaseline()
    {
        // Arrange
        var options = Enumerable.Range(0, 4)
            .Select(i => new FakeGenerationOptions
            {
                Seed = 100 + i,
                Clock = FakeClock.At(new DateTimeOffset(2030 + i, 3, 1, 0, 0, 0, TimeSpan.Zero)),
            })
            .ToArray();
        var scenario = Scenario(nameof(OverlappingScenario));
        var expected = options.Select(o => Serialize(ScenarioCatalog.Invoke(scenario, Schema, o))).ToArray();
        using var barrier = new Barrier(options.Length);
        var overrides = new Dictionary<string, object?> { ["barrier"] = barrier };

        // Act: every factory waits at the barrier inside its invocation, so all invocations are in flight together
        var actual = await Task.WhenAll(options.Select(o => Task.Factory.StartNew(
            () => Serialize(ScenarioCatalog.Invoke(scenario, Schema, o, overrides)),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));

        // Assert
        expected.Distinct().Count().ShouldBe(options.Length);
        for (var i = 0; i < options.Length; i++)
        {
            expected[i].ShouldContain($"{2030 + i}-03-01");
        }

        actual.ShouldBe(expected);
    }

    [Fact]
    public void GivenNestedInvocationThatThrows_WhenOuterContinues_ThenOuterSeedClockAndIdentityAreRestored()
    {
        // Arrange
        var options = new FakeGenerationOptions
        {
            Seed = 41,
            Clock = FakeClock.At(new DateTimeOffset(2033, 8, 9, 0, 0, 0, TimeSpan.Zero)),
        };
        var scenario = Scenario(nameof(OuterScenario));

        // Act
        string withoutNested = Serialize(ScenarioCatalog.Invoke(scenario, Schema, options));
        string afterFailedNested = Serialize(ScenarioCatalog.Invoke(
            scenario, Schema, options, new Dictionary<string, object?> { ["invokeFailingNested"] = true }));

        // Assert
        withoutNested.ShouldContain("2033-08-09");
        afterFailedNested.ShouldBe(withoutNested);
    }

    private static ScenarioContext OverlappingScenario(IFhirSchemaProvider schemaProvider, Barrier? barrier = null)
    {
        if (barrier is not null && !barrier.SignalAndWait(BarrierTimeout))
        {
            throw new TimeoutException("Not every invocation reached the barrier.");
        }

        return schemaProvider.GetDiabeticPatient();
    }

    private static ScenarioContext OuterScenario(IFhirSchemaProvider schemaProvider, bool invokeFailingNested = false)
    {
        if (invokeFailingNested)
        {
            var nestedOptions = new FakeGenerationOptions
            {
                Seed = 999,
                Clock = FakeClock.At(new DateTimeOffset(2044, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            };
            Should.Throw<ScenarioInvocationException>(
                () => ScenarioCatalog.Invoke(Scenario(nameof(FailingScenario)), schemaProvider, nestedOptions));
        }

        return new ScenarioBuilder(schemaProvider).WithPatient(age: 40).AddWellnessVisit().Build();
    }

    private static ScenarioContext FailingScenario(IFhirSchemaProvider schemaProvider)
    {
        new ScenarioBuilder(schemaProvider).WithPatient(age: 30).Build();
        throw new InvalidOperationException("Nested scenario failed after building.");
    }

    private static DiscoveredScenario Scenario(string methodName) => new()
    {
        Id = methodName,
        Title = methodName,
        Parameters = [],
        Method = typeof(CatalogConcurrencyTests).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!,
    };

    private static string Serialize(ScenarioContext context) =>
        string.Join("\n", context.AllResources.Select(resource => resource.SerializeToString()));
}