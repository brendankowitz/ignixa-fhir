// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;
using Ignixa.FhirFakes.Cohort.Providers;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Running;

/// <summary>
/// A shard <c>[a, b)</c> emits facility <c>f</c>'s reference resources if and only if <c>a ≤ f·patientsPerFacility &lt; b</c>,
/// immediately before that facility's first patient. A <c>--range</c> run also emits the facility its first patient belongs to.
/// </summary>
public sealed class ReferenceOwnershipTests : IDisposable
{
    private const int PatientsPerFacility = 4;

    // Two and a half facilities' worth of patients.
    private const long Patients = 10;

    private static readonly EffectiveModel SmallFacilities = Patched($$$"""{"topology":{"patientsPerFacility":{{{PatientsPerFacility}}}}}""");

    private static readonly ResourceKind[] ReferenceKinds =
        [ResourceKind.Organization, ResourceKind.Location, ResourceKind.MedicationCatalogEntry, ResourceKind.CompoundMedication];

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    public async Task GivenAnyShardSplit_WhenRun_ThenEachFacilityEmittedExactlyOnce(int shards)
    {
        // Arrange
        string root = _temp.Sub($"split-{shards}");
        var facility = new InMemoryResourceWriter();
        CohortEngine.Create(SmallFacilities, new EngineOptions(Seed)).GenerateReference(0, facility);

        // Act
        await RunShardsAsync(root, Patients, shards, model: SmallFacilities);

        // Assert
        List<JsonObject> organizations = Resources(root, ResourceKind.Organization);
        organizations.Select(o => (string)o["id"]!).ShouldBe(
            Enumerable.Range(0, 3).Select(f => ReferenceProvider.OrganizationId(Seed, f)));
        foreach (ResourceKind kind in ReferenceKinds)
        {
            List<JsonObject> resources = Resources(root, kind);
            resources.Count.ShouldBe(3 * facility.Get(kind).Count, kind.ToString());
            resources.Select(r => (string)r["id"]!).Distinct().Count().ShouldBe(resources.Count, kind.ToString());
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    public async Task GivenShardSplit_WhenConcatenatedPerType_ThenEqualsSingleRunIncludingReferenceKinds(int shards)
    {
        // Arrange
        string single = _temp.Sub("single");
        string split = _temp.Sub($"split-{shards}");

        // Act
        await RunShardsAsync(single, Patients, 1, model: SmallFacilities);
        await RunShardsAsync(split, Patients, shards, partSize: 1, model: SmallFacilities);

        // Assert: G2.
        SortedDictionary<string, string> expected = ConcatenatedByKind(single);
        ConcatenatedByKind(split).ShouldBe(expected);
        expected.Keys.ShouldContain("Organization/organization");
        expected.Keys.ShouldContain("Medication/compound-medication");
    }

    [Fact]
    public async Task GivenShards_WhenRun_ThenEachShardOwnsExactlyTheFacilitiesStartingInItsRange()
    {
        // Arrange: [0, 3) owns facility 0; [3, 6) owns facility 1 (first patient 4); [6, 8) owns none; [8, 10) owns facility 2.
        (long First, long End, long[] Facilities)[] shards = [(0, 3, [0]), (3, 6, [1]), (6, 8, []), (8, 10, [2])];
        string root = _temp.Sub("owned");

        for (int i = 0; i < shards.Length; i++)
        {
            // Act
            (await RunAsync(new LocalFileSink(root), Options(shards[i].First, shards[i].End, shard: i), SmallFacilities)).ShouldBe(ExitCodes.Ok);

            // Assert
            ShardManifest manifest = ReadManifest(root, i);
            List<string> organizations = [.. PartFiles(root)
                .Where(path => path.StartsWith(RunLayout.PartPrefix(ResourceKind.Organization, i), StringComparison.Ordinal))
                .SelectMany(path => Lines(root, path))
                .Select(line => (string)JsonNode.Parse(line)!["id"]!)];
            organizations.ShouldBe(shards[i].Facilities.Select(f => ReferenceProvider.OrganizationId(Seed, f)), $"shard {i}");
            manifest.Kinds[nameof(ResourceKind.Organization)].Resources.ShouldBe(shards[i].Facilities.Length, $"shard {i}");
        }
    }

    [Fact]
    public async Task GivenRun_WhenReferencesResolvedAcrossAllShards_ThenNoneDangle()
    {
        // Arrange
        string root = _temp.Sub("integrity");
        await RunShardsAsync(root, Patients, 3, model: SmallFacilities);
        List<JsonObject> resources = [.. ResourceKinds.All.SelectMany(kind => Resources(root, kind.Kind))];
        HashSet<string> emitted = [.. resources.Select(r => $"{r["resourceType"]}/{r["id"]}")];

        // Act
        List<string> references = [.. resources.SelectMany(r => ReferencesIn(r))];

        // Assert
        references.ShouldNotBeEmpty();
        references.ShouldAllBe(reference => emitted.Contains(reference));
        references.ShouldContain(reference => reference.StartsWith("Organization/", StringComparison.Ordinal));
        references.ShouldContain(reference => reference.StartsWith("Location/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("1:3", 0, 0)]
    [InlineData("2:6", 0, 1)]
    [InlineData("4:6", 1, 1)]
    [InlineData("7:10", 1, 2)]
    public async Task GivenARangeRun_WhenRun_ThenItHoldsEveryFacilityOfItsPatientsAsTheFullRunWritesThemAndNothingDangles(string range, int firstFacility, int lastFacility)
    {
        // Arrange
        string root = _temp.Sub("range");
        CohortEngine engine = CohortEngine.Create(SmallFacilities, new EngineOptions(Seed));
        var facilities = new InMemoryResourceWriter();
        for (int facility = firstFacility; facility <= lastFacility; facility++)
        {
            engine.GenerateReference(facility, facilities);
        }

        // Act
        using var error = new StringWriter();
        int exit = await RunCommand.Create(_ => null)
            .Parse(["--range", range, "--density", "chart=0.1", "--set", $"topology.patientsPerFacility={PatientsPerFacility}", "--out", root])
            .InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = error });

        // Assert
        exit.ShouldBe(ExitCodes.Ok, error.ToString());
        foreach (ResourceKind kind in ReferenceKinds)
        {
            string written = string.Concat(PartFiles(root).Where(path => KindOf(path) == kind).Order(StringComparer.Ordinal).Select(path => Encoding.UTF8.GetString(ReadPart(root, path))));
            written.ShouldBe(facilities.ToNdjson(kind), kind.ToString());
        }

        List<JsonObject> resources = [.. ResourceKinds.All.SelectMany(kind => Resources(root, kind.Kind))];
        HashSet<string> emitted = [.. resources.Select(r => $"{r["resourceType"]}/{r["id"]}")];
        resources.SelectMany(r => ReferencesIn(r)).Where(reference => !emitted.Contains(reference)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenZeroPatients_WhenRun_ThenNoFacilitiesEmitted()
    {
        // Arrange
        string root = _temp.Sub("empty");

        // Act
        (await RunAsync(new LocalFileSink(root), Options(0, 0), SmallFacilities)).ShouldBe(ExitCodes.Ok);

        // Assert
        PartFiles(root).ShouldBeEmpty();
        ReadManifest(root, 0).Kinds[nameof(ResourceKind.Organization)].ShouldBe(new KindTotals(0, 0));
    }

    [Fact]
    public async Task GivenOneBytePartSize_WhenRun_ThenEachReferenceKindHasOnePartPerFacilityHoldingThatFacilityInOrder()
    {
        // Arrange: a one-byte part size rolls every kind at every patient boundary, and a facility's reference
        // resources travel with its first patient, so each reference kind has exactly one part per facility, numbered
        // in facility order, holding exactly that facility's resources.
        string root = _temp.Sub("order");
        CohortEngine engine = CohortEngine.Create(SmallFacilities, new EngineOptions(Seed));
        InMemoryResourceWriter[] facilities = [.. Enumerable.Range(0, 3).Select(f =>
        {
            var writer = new InMemoryResourceWriter();
            engine.GenerateReference(f, writer);
            return writer;
        })];

        // Act
        (await RunAsync(new LocalFileSink(root), Options(0, Patients, partSize: 1), SmallFacilities)).ShouldBe(ExitCodes.Ok);

        // Assert
        foreach (ResourceKind kind in ReferenceKinds)
        {
            string[] parts = [.. PartFiles(root).Where(path => KindOf(path) == kind).Order(StringComparer.Ordinal)
                .Select(path => Encoding.UTF8.GetString(ReadPart(root, path)))];
            parts.ShouldBe(facilities.Select(f => f.ToNdjson(kind)), kind.ToString());
        }
    }

    private static List<JsonObject> Resources(string root, ResourceKind kind) =>
        [.. PartFiles(root)
            .Where(path => KindOf(path) == kind)
            .Order(StringComparer.Ordinal)
            .SelectMany(path => Lines(root, path))
            .Select(line => (JsonObject)JsonNode.Parse(line)!)];

    private static IEnumerable<string> Lines(string root, string path) =>
        Encoding.UTF8.GetString(ReadPart(root, path)).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static IEnumerable<string> ReferencesIn(JsonNode? node) => node switch
    {
        JsonObject obj => obj.SelectMany(p => p.Key == "reference" ? [(string)p.Value!] : ReferencesIn(p.Value)),
        JsonArray array => array.SelectMany(ReferencesIn),
        _ => [],
    };
}
