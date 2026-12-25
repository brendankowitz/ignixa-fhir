// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

/// <summary>
/// <see cref="ImportManifestFile"/> writes one import manifest up to its input limit and a numbered set above it. The limit is
/// passed small here; the parts exist only in the manifests.
/// </summary>
public sealed class ImportManifestFileTests : IDisposable
{
    private const string Prefix = "https://account.example.org/container/run";

    private readonly TempDirectory _temp = new();
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public void Dispose()
    {
        _temp.Dispose();
        _output.Dispose();
        _error.Dispose();
    }

    [Fact]
    public async Task GivenAsManyInputsAsTheLimit_WhenWritten_ThenOneFileWithPinnedBytes()
    {
        // Act
        await WriteAsync([Shard(0, parts: 1), Shard(1, parts: 1)], maxInputsPerFile: 2);

        // Assert
        Files(_temp.Path).ShouldBe([RunLayout.ImportManifestFile]);
        (await File.ReadAllTextAsync(FullPath(_temp.Path, RunLayout.ImportManifestFile))).ShouldBe(
            """
            {
              "resourceType": "Parameters",
              "parameter": [
                {
                  "name": "inputFormat",
                  "valueCode": "application/fhir+ndjson"
                },
                {
                  "name": "mode",
                  "valueCode": "IncrementalLoad"
                },
                {
                  "name": "input",
                  "part": [
                    {
                      "name": "type",
                      "valueCode": "Observation"
                    },
                    {
                      "name": "url",
                      "valueUri": "https://account.example.org/container/run/Observation/lab-observation/s000000-p0000.ndjson"
                    }
                  ]
                },
                {
                  "name": "input",
                  "part": [
                    {
                      "name": "type",
                      "valueCode": "Observation"
                    },
                    {
                      "name": "url",
                      "valueUri": "https://account.example.org/container/run/Observation/lab-observation/s000001-p0000.ndjson"
                    }
                  ]
                }
              ]
            }

            """.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task GivenManyInputsUnderTheLimit_WhenWritten_ThenTheBytesAreTheBuildersIndented()
    {
        // Arrange: enough inputs that the file is flushed several times.
        ShardManifest[] manifests = [Shard(0, parts: 900), Shard(1, parts: 700)];

        // Act
        await WriteAsync(manifests, ImportManifestFile.MaxInputsPerFile);

        // Assert
        (await File.ReadAllTextAsync(FullPath(_temp.Path, RunLayout.ImportManifestFile)))
            .ShouldBe(ModelCommand.Indented(ImportManifestBuilder.Build(manifests, Prefix)));
    }

    [Fact]
    public async Task GivenMoreInputsThanTheLimit_WhenWritten_ThenNumberedFilesListEveryInputOnceInOrderAndEachIsARequest()
    {
        // Arrange: 7 inputs, given out of shard order, one shard crossing two file ends.
        ShardManifest[] manifests = [Shard(2, parts: 1), Shard(0, parts: 1), Shard(1, parts: 5)];

        // Act
        await WriteAsync(manifests, maxInputsPerFile: 3);

        // Assert
        string[] files = ["import-manifest-0001.json", "import-manifest-0002.json", "import-manifest-0003.json"];
        Files(_temp.Path).ShouldBe(files);
        JsonNode[] requests = [.. files.Select(file => JsonNode.Parse(File.ReadAllText(FullPath(_temp.Path, file)))!)];
        requests.Select(request => Urls(request).Length).ShouldBe([3, 3, 1]);
        requests.SelectMany(Urls).ShouldBe(Urls(ImportManifestBuilder.Build(manifests, Prefix)));
        foreach (JsonNode request in requests)
        {
            request["resourceType"]!.GetValue<string>().ShouldBe("Parameters");
            request["parameter"]!.AsArray().Take(2).Select(parameter => parameter!["name"]!.GetValue<string>()).ShouldBe(["inputFormat", "mode"]);
        }

        _output.ToString().ShouldContain("import-manifest-0001.json to import-manifest-0003.json");
        _output.ToString().ShouldContain("own $import request");
    }

    [Fact]
    public async Task GivenALargerSet_WhenRewrittenSmallerThenAsOneFile_ThenNoStaleFileSurvives()
    {
        // Act / Assert
        await WriteAsync([Shard(0, parts: 9)], maxInputsPerFile: 2);
        Files(_temp.Path).Length.ShouldBe(5);
        await WriteAsync([Shard(0, parts: 3)], maxInputsPerFile: 2);
        Files(_temp.Path).ShouldBe(["import-manifest-0001.json", "import-manifest-0002.json"]);
        await WriteAsync([Shard(0, parts: 2)], maxInputsPerFile: 2);
        Files(_temp.Path).ShouldBe([RunLayout.ImportManifestFile]);
        await WriteAsync([Shard(0, parts: 3)], maxInputsPerFile: 2);
        Files(_temp.Path).ShouldBe(["import-manifest-0001.json", "import-manifest-0002.json"]);
    }

    [Theory]
    [InlineData(0, false, "the run has no parts")]
    [InlineData(5, true, "uncompressed")]
    public async Task GivenNothingToImport_WhenWritten_ThenEveryEarlierFileIsRemovedAndOutputSaysWhy(int parts, bool compressed, string reason)
    {
        // Arrange
        await WriteAsync([Shard(0, parts: 5)], maxInputsPerFile: 2);

        // Act
        await WriteAsync([Shard(0, parts) with { Compressed = compressed }], maxInputsPerFile: 2);

        // Assert
        Files(_temp.Path).ShouldBeEmpty();
        _output.ToString().ShouldContain($"No {RunLayout.ImportManifestFile} written: ");
        _output.ToString().ShouldContain(reason);
    }

    [Fact]
    public async Task GivenAFileThatCannotBeWritten_WhenWritten_ThenTheFailurePropagatesAndNoTempFileIsLeft()
    {
        // Arrange
        var sink = new InterceptingSink(new LocalFileSink(_temp.Path))
        {
            BeforeCommit = path =>
            {
                if (path == "import-manifest-0002.json")
                {
                    throw new IOException("disk full");
                }
            },
        };

        // Act
        IOException exception = await Should.ThrowAsync<IOException>(
            () => ImportManifestFile.WriteAsync(sink, [Shard(0, parts: 5)], Prefix, _output, _error, maxInputsPerFile: 2, CancellationToken.None));

        // Assert
        exception.Message.ShouldBe("disk full");
        Files(_temp.Path).ShouldBe(["import-manifest-0001.json"]);
        _output.ToString().ShouldBeEmpty();
    }

    private static string[] Urls(JsonNode request) =>
        [.. request["parameter"]!.AsArray().Skip(2).Select(input => input!["part"]![1]!["valueUri"]!.GetValue<string>())];

    private static ShardManifest Shard(int shard, int parts) => new(
        ShardIndex: shard,
        FirstPatient: shard,
        EndPatient: shard + 1,
        Kinds: new SortedDictionary<string, KindTotals>(StringComparer.Ordinal),
        Parts: [.. Enumerable.Range(0, parts).Select(part => new PartRecord(
            "LabObservation", RunLayout.PartPath(Engine.ResourceKind.LabObservation, shard, part, compressed: false), 1, 1, new string('0', 64)))],
        FaultCounts: new SortedDictionary<string, long>(StringComparer.Ordinal),
        ModelHash: "00112233445566778899aabbccddeeff",
        EngineVersion: CohortInfo.EngineVersion,
        Seed: Seed,
        Truncations: 0,
        Compressed: false);

    private Task WriteAsync(ShardManifest[] manifests, int maxInputsPerFile) =>
        ImportManifestFile.WriteAsync(new LocalFileSink(_temp.Path), manifests, Prefix, _output, _error, maxInputsPerFile, CancellationToken.None);
}
