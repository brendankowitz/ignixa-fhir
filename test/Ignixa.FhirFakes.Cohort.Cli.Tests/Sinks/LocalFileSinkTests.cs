// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Ignixa.FhirFakes.Cohort.Cli.Sinks;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Sinks;

public sealed class LocalFileSinkTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cohort-sink-tests", Guid.NewGuid().ToString("N"));
    private readonly LocalFileSink _sink;

    public LocalFileSinkTests()
    {
        _sink = new LocalFileSink(_root);
    }

    private static CancellationToken Ct => CancellationToken.None;

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task GivenManyConcurrentCreators_WhenEachTriesToCreateTheSameFile_ThenExactlyOneWinsAndItsBytesAreTheFiles()
    {
        // Arrange
        byte[][] contents = [.. Enumerable.Range(0, 16).Select(i => Encoding.UTF8.GetBytes($"creator {i}"))];

        // Act
        bool[] created = await Task.WhenAll(contents.Select(content => Task.Run(() => _sink.TryCreateSmallFileAsync("plan.json", content, Ct))));

        // Assert
        created.Count(won => won).ShouldBe(1);
        (await File.ReadAllBytesAsync(Path.Combine(_root, "plan.json"))).ShouldBe(contents[Array.IndexOf(created, true)]);
        Directory.GetFiles(_root).Select(Path.GetFileName).ShouldBe(["plan.json"]);
    }

    [Fact]
    public async Task GivenAnExistingFile_WhenCreatedAgain_ThenFalseAndTheFileIsUnchanged()
    {
        // Arrange
        (await _sink.TryCreateSmallFileAsync("plan.json", "first"u8.ToArray(), Ct)).ShouldBeTrue();

        // Act
        bool created = await _sink.TryCreateSmallFileAsync("plan.json", "second"u8.ToArray(), Ct);

        // Assert
        created.ShouldBeFalse();
        (await File.ReadAllTextAsync(Path.Combine(_root, "plan.json"))).ShouldBe("first");
        Directory.GetFiles(_root).Select(Path.GetFileName).ShouldBe(["plan.json"]);
    }

    [Fact]
    public async Task GivenWrittenBytes_WhenCommitted_ThenContentAndHashMatch()
    {
        // Arrange
        var bytes = Encoding.UTF8.GetBytes("{\"resourceType\":\"Patient\"}\n{\"resourceType\":\"Patient\"}\n");

        // Act
        PartCommit commit;
        await using (var writer = await _sink.BeginPartAsync("Patient/s000000-p0000.ndjson", Ct))
        {
            await writer.Stream.WriteAsync(bytes.AsMemory(0, 10), Ct);
            writer.Stream.Write(bytes.AsSpan(10));
            commit = await writer.CommitAsync(Ct);
        }

        // Assert
        var path = Path.Combine(_root, "Patient", "s000000-p0000.ndjson");
        commit.ShouldSatisfyAllConditions(
            () => File.ReadAllBytes(path).ShouldBe(bytes),
            () => commit.Sha256.ShouldBe(Convert.ToHexStringLower(SHA256.HashData(bytes))),
            () => commit.Length.ShouldBe(bytes.Length));
    }

    [Fact]
    public async Task GivenNestedPath_WhenCommitted_ThenDirectoriesCreated()
    {
        // Act
        await WriteAsync("Observation/lab-observation/s000012-p0003.ndjson", "x\n");

        // Assert
        File.Exists(Path.Combine(_root, "Observation", "lab-observation", "s000012-p0003.ndjson")).ShouldBeTrue();
    }

    [Fact]
    public async Task GivenEmptyPart_WhenCommitted_ThenEmptyHash()
    {
        // Act
        await using var writer = await _sink.BeginPartAsync("empty.ndjson", Ct);
        var commit = await writer.CommitAsync(Ct);

        // Assert
        commit.ShouldBe(new PartCommit(Convert.ToHexStringLower(SHA256.HashData([])), 0));
    }

    [Fact]
    public async Task GivenDisposeWithoutCommit_WhenListed_ThenNothing() => (await DisposeUncommittedThenList()).ShouldBeEmpty();

    [Fact]
    public async Task GivenDisposeWithoutCommit_WhenDirectoryInspected_ThenNoTempFileRemains()
    {
        // Act
        await DisposeUncommittedThenList();

        // Assert
        Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenUncommittedPart_WhenInspected_ThenTempFileBesideTarget()
    {
        // Act
        await using var writer = await _sink.BeginPartAsync("dir/part.ndjson", Ct);
        writer.Stream.WriteByte(1);

        // Assert
        Directory.EnumerateFiles(Path.Combine(_root, "dir")).Select(f => Path.GetFileName(f)).ShouldHaveSingleItem()
            .ShouldMatch(@"^part\.ndjson\.[0-9a-f]+\.tmp$");
    }

    [Fact]
    public async Task GivenEscapingPath_WhenBegin_ThenArgumentException() =>
        await Should.ThrowAsync<ArgumentException>(() => _sink.BeginPartAsync("../escape.ndjson", Ct));

    [Theory]
    [InlineData("")]
    [InlineData("a/../../escape.ndjson")]
    [InlineData("a/..")]
    [InlineData("./a.ndjson")]
    [InlineData("/rooted.ndjson")]
    [InlineData("C:/rooted.ndjson")]
    [InlineData("C:rooted.ndjson")]
    [InlineData(@"a\b.ndjson")]
    [InlineData("a//b.ndjson")]
    [InlineData("a/")]
    [InlineData("a/b.ndjson.tmp")]
    public async Task GivenInvalidPath_WhenUsed_ThenArgumentException(string relativePath)
    {
        // Act + Assert
        await Should.ThrowAsync<ArgumentException>(() => _sink.BeginPartAsync(relativePath, Ct));
        await Should.ThrowAsync<ArgumentException>(() => _sink.WriteSmallFileAsync(relativePath, new byte[] { 1 }, Ct));
        await Should.ThrowAsync<ArgumentException>(() => _sink.ExistsAsync(relativePath, Ct));
        await Should.ThrowAsync<ArgumentException>(() => _sink.DeleteAsync(relativePath, Ct));
        Directory.Exists(_root).ShouldBeFalse();
    }

    [Theory]
    [InlineData("../")]
    [InlineData("/abs")]
    [InlineData(@"a\")]
    public async Task GivenInvalidPrefix_WhenListed_ThenArgumentException(string prefix) =>
        await Should.ThrowAsync<ArgumentException>(() => _sink.ListAsync(prefix, Ct));

    [Fact]
    public async Task GivenCommittedFiles_WhenListed_ThenOrdinalSortedForwardSlashPaths()
    {
        // Arrange
        foreach (var path in new[] { "b/2.ndjson", "a/9.ndjson", "Z.ndjson", "a/10.ndjson", "plan.json" })
        {
            await WriteAsync(path, path);
        }

        await using var inFlight = await _sink.BeginPartAsync("a/11.ndjson", Ct);

        // Act
        var all = await _sink.ListAsync(string.Empty, Ct);
        var underA = await _sink.ListAsync("a/", Ct);
        var startingA1 = await _sink.ListAsync("a/1", Ct);
        var missing = await _sink.ListAsync("missing/", Ct);

        // Assert
        all.ShouldSatisfyAllConditions(
            () => all.ShouldBe(["Z.ndjson", "a/10.ndjson", "a/9.ndjson", "b/2.ndjson", "plan.json"]),
            () => underA.ShouldBe(["a/10.ndjson", "a/9.ndjson"]),
            () => startingA1.ShouldBe(["a/10.ndjson"]),
            () => missing.ShouldBeEmpty());
    }

    [Fact]
    public async Task GivenNoRunDirectory_WhenListed_ThenEmpty() => (await _sink.ListAsync(string.Empty, Ct)).ShouldBeEmpty();

    [Fact]
    public async Task GivenMissingDirectory_WhenDeleted_ThenNoError() =>
        await Should.NotThrowAsync(() => _sink.DeleteAsync("missing/part.ndjson", Ct));

    [Fact]
    public async Task GivenCommittedPart_WhenCommittedAgain_ThenInvalidOperation()
    {
        // Arrange
        await using var writer = await _sink.BeginPartAsync("twice.ndjson", Ct);
        await writer.CommitAsync(Ct);

        // Act + Assert
        await Should.ThrowAsync<InvalidOperationException>(() => writer.CommitAsync(Ct));
    }

    [Fact]
    public async Task GivenCancelledToken_WhenCommitted_ThenCanceledAndNothingCommitted()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        await using (var writer = await _sink.BeginPartAsync("cancelled.ndjson", Ct))
        {
            writer.Stream.WriteByte(1);
            await cts.CancelAsync();

            // Act + Assert
            await Should.ThrowAsync<OperationCanceledException>(() => writer.CommitAsync(cts.Token));
        }

        Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenCancelledToken_WhenBegin_ThenCanceled()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // Act + Assert
        await Should.ThrowAsync<OperationCanceledException>(() => _sink.BeginPartAsync("x.ndjson", cts.Token));
    }

    [Fact]
    public async Task GivenCallerDisposesStream_WhenCommitted_ThenCompressedContentCommitted()
    {
        // Arrange
        var text = "{\"resourceType\":\"Encounter\"}\n";
        PartCommit commit;
        await using (var writer = await _sink.BeginPartAsync("Encounter/s000000-p0000.ndjson.gz", Ct))
        {
            await using (var gzip = new GZipStream(writer.Stream, CompressionLevel.Fastest))
            {
                await gzip.WriteAsync(Encoding.UTF8.GetBytes(text), Ct);
            }

            // Act
            commit = await writer.CommitAsync(Ct);
        }

        // Assert
        var stored = await File.ReadAllBytesAsync(Path.Combine(_root, "Encounter", "s000000-p0000.ndjson.gz"), Ct);
        await using var decompressed = new GZipStream(new MemoryStream(stored), CompressionMode.Decompress);
        using var reader = new StreamReader(decompressed, Encoding.UTF8);
        var roundTripped = await reader.ReadToEndAsync(Ct);
        stored.ShouldSatisfyAllConditions(
            () => roundTripped.ShouldBe(text),
            () => commit.Sha256.ShouldBe(Convert.ToHexStringLower(SHA256.HashData(stored))),
            () => commit.Length.ShouldBe(stored.Length));
    }

    [Fact]
    public async Task GivenExistingFile_WhenRecommitted_ThenReplaced()
    {
        // Arrange
        await WriteAsync("part.ndjson", "old content that is longer\n");

        // Act
        await WriteAsync("part.ndjson", "new\n");

        // Assert
        (await File.ReadAllTextAsync(Path.Combine(_root, "part.ndjson"), Ct)).ShouldBe("new\n");
    }

    [Fact]
    public async Task GivenSmallFile_WhenWritten_ThenExistsWithContentAndDeletable()
    {
        // Arrange
        var bytes = Encoding.UTF8.GetBytes("{\"shard\":0}");

        // Act
        await _sink.WriteSmallFileAsync("manifests/shard-000000.json", bytes, Ct);
        var existed = await _sink.ExistsAsync("manifests/shard-000000.json", Ct);
        var content = await File.ReadAllBytesAsync(Path.Combine(_root, "manifests", "shard-000000.json"), Ct);
        await _sink.DeleteAsync("manifests/shard-000000.json", Ct);
        await _sink.DeleteAsync("manifests/shard-000000.json", Ct);

        // Assert
        bytes.ShouldSatisfyAllConditions(
            () => existed.ShouldBeTrue(),
            () => content.ShouldBe(bytes));
        (await _sink.ExistsAsync("manifests/shard-000000.json", Ct)).ShouldBeFalse();
        (await _sink.ListAsync(string.Empty, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenEightConcurrentIdenticalCommits_WhenDone_ThenOneValidFile()
    {
        // Arrange
        var bytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("{\"resourceType\":\"Observation\"}\n", 20_000)));
        var expectedHash = Convert.ToHexStringLower(SHA256.HashData(bytes));

        // Act
        var commits = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(
            async () =>
            {
                await using var writer = await _sink.BeginPartAsync("Observation/same.ndjson", Ct);
                await writer.Stream.WriteAsync(bytes, Ct);
                return await writer.CommitAsync(Ct);
            },
            Ct)));

        // Assert
        commits.ShouldAllBe(c => c.Sha256 == expectedHash && c.Length == bytes.Length);
        (await _sink.ListAsync(string.Empty, Ct)).ShouldBe(["Observation/same.ndjson"]);
        Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).ShouldHaveSingleItem();
        (await File.ReadAllBytesAsync(Path.Combine(_root, "Observation", "same.ndjson"), Ct)).ShouldBe(bytes);
    }

    [Fact]
    public async Task GivenSmallFile_WhenReadBack_ThenSameBytes()
    {
        // Arrange
        byte[] content = Encoding.UTF8.GetBytes("{\"shardIndex\":0}\n");
        await _sink.WriteSmallFileAsync("_manifests/shard-000000.json", content, Ct);

        // Act
        byte[] read = await _sink.ReadSmallFileAsync("_manifests/shard-000000.json", Ct);

        // Assert
        read.ShouldBe(content);
    }

    [Fact]
    public async Task GivenMissingFile_WhenRead_ThenFileNotFound() =>
        await Should.ThrowAsync<FileNotFoundException>(() => _sink.ReadSmallFileAsync("_manifests/missing.json", Ct));

    [Fact]
    public async Task GivenInvalidPath_WhenRead_ThenArgumentException() =>
        await Should.ThrowAsync<ArgumentException>(() => _sink.ReadSmallFileAsync("../outside.json", Ct));

    private async Task WriteAsync(string relativePath, string content)
    {
        await using var writer = await _sink.BeginPartAsync(relativePath, Ct);
        await writer.Stream.WriteAsync(Encoding.UTF8.GetBytes(content), Ct);
        await writer.CommitAsync(Ct);
    }

    private async Task<IReadOnlyList<string>> DisposeUncommittedThenList()
    {
        await using (var writer = await _sink.BeginPartAsync("Patient/s000000-p0000.ndjson", Ct))
        {
            await writer.Stream.WriteAsync(Encoding.UTF8.GetBytes("{\"resourceType\":\"Patient\"}\n"), Ct);
        }

        return await _sink.ListAsync(string.Empty, Ct);
    }
}
