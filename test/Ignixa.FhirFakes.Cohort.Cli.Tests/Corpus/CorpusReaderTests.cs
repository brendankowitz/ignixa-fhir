// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.IO.Compression;
using System.Text;
using Ignixa.FhirFakes.Cohort.Cli.Corpus;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Ignixa.FhirFakes.Cohort.Learning;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Corpus;

/// <summary>
/// The corpus reader's integrity and hygiene checks: archives and gzip streams corrupt in ways the platform's readers may
/// accept silently, entry names that must not be trusted, and the metadata files archivers add.
/// </summary>
public sealed class CorpusReaderTests : IDisposable
{
    private static readonly byte[] EndOfCentralDirectory = [0x50, 0x4B, 0x05, 0x06];

    private readonly TempDirectory _temp = new();

    public CorpusReaderTests() => Directory.CreateDirectory(_temp.Path);

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void GivenTheStandardCheckInput_WhenHashed_ThenTheKnownCrc32()
    {
        // Arrange
        var crc = new Crc32();

        // Act
        crc.Append("1234"u8);
        crc.Append("56789"u8);

        // Assert
        crc.Value.ShouldBe(0xCBF43926u);
    }

    [Theory]
    [InlineData(CompressionLevel.NoCompression)]
    [InlineData(CompressionLevel.Optimal)]
    public async Task GivenAZipEntryWithAFlippedBit_WhenRead_ThenInvalidDataNamesTheEntry(CompressionLevel level)
    {
        // Arrange: a bit in the first entry's data, past its local header.
        byte[] zip = Zip(level, ("export/Patient.ndjson", Lines(2000)), ("export/Other.ndjson", Lines(10)));
        zip[30 + "export/Patient.ndjson".Length + 500] ^= 0x04;
        Write("part/corpus.zip", zip);

        // Act
        var exception = await Should.ThrowAsync<InvalidDataException>(() => ReadAllAsync(_temp.Path));

        // Assert
        exception.Message.ShouldStartWith("part/corpus.zip/export/Patient.ndjson: ");
    }

    [Fact]
    public async Task GivenAZipWhoseCentralDirectoryHeaderIsCorrupt_WhenRead_ThenInvalidDataNamesTheArchive()
    {
        // Arrange: the second entry's central directory signature.
        byte[] zip = Zip(CompressionLevel.Optimal, ("a.ndjson", Lines(10)), ("b.ndjson", Lines(10)));
        zip[IndexOfSignature(zip, [0x50, 0x4B, 0x01, 0x02], occurrence: 2) + 2] = 0x09;
        Write("part/corpus.zip", zip);

        // Act
        var exception = await Should.ThrowAsync<InvalidDataException>(() => ReadAllAsync(_temp.Path));

        // Assert
        exception.Message.ShouldStartWith("part/corpus.zip: ");
    }

    [Fact]
    public async Task GivenAnEmptyZipWithAnArchiveComment_WhenRead_ThenNoRecordsAndNoError()
    {
        // Arrange: an end-of-central-directory record recording no entries, followed by its five-byte comment.
        byte[] zip = new byte[22 + 5];
        EndOfCentralDirectory.CopyTo(zip, 0);
        zip[20] = 5;
        "about"u8.CopyTo(zip.AsSpan(22));
        string input = Write("empty.zip", zip);
        var reader = new CorpusReader();

        // Act
        List<CorpusRecord> records = await ReadAllAsync(input, reader);

        // Assert
        records.ShouldBeEmpty();
        reader.Files.ShouldBe(0);
    }

    [Fact]
    public async Task GivenAZipListingNoEntryWhoseEndRecordCannotBeRead_WhenRead_ThenInvalidDataSaysItHoldsDataButNoEntry()
    {
        // Arrange: the directory claims no entries (size 0, starting at the end record), so the platform lists none, and
        // trailing bytes past the end record's comment hide the recorded count, leaving only the length to go by.
        byte[] zip = Zip(CompressionLevel.Optimal, ("a.ndjson", Lines(10)));
        int end = IndexOfSignature(zip, EndOfCentralDirectory, occurrence: 1);
        zip.AsSpan(end + 8, 8).Clear();
        BitConverter.GetBytes(end).CopyTo(zip, end + 16);
        string input = Write("corpus.zip", [.. zip, 7, 7, 7]);

        // Act
        var exception = await Should.ThrowAsync<InvalidDataException>(() => ReadAllAsync(input));

        // Assert
        exception.Message.ShouldBe("corpus.zip: the archive is corrupt: it holds data but no entry can be read.");
    }

    [Fact]
    public async Task GivenConcatenatedGzipMembers_WhenRead_ThenRejectedAsCorrupt()
    {
        // Arrange
        string input = Write("Patient.ndjson.gz", [.. Gzip(Lines(5)), .. Gzip(Lines(5))]);

        // Act
        var exception = await Should.ThrowAsync<InvalidDataException>(() => ReadAllAsync(input));

        // Assert
        exception.Message.ShouldStartWith("Patient.ndjson.gz: ");
        exception.Message.ShouldContain("concatenated");
    }

    [Fact]
    public async Task GivenMacOsMetadataInADirectoryAndAZip_WhenRead_ThenSkippedAndCounted()
    {
        // Arrange
        Write("Patient.ndjson", Lines(3));
        Write("._Patient.ndjson", [0, 5, 22, 7]);
        Write("__MACOSX/Patient.ndjson", [0, 5, 22, 7]);
        Write(
            "corpus.zip",
            Zip(CompressionLevel.Optimal, ("export/Patient.ndjson", Lines(2)), ("__MACOSX/export/._Patient.ndjson", [0, 5, 22, 7]), ("export/._x.ndjson.gz", [0, 5])));
        var reader = new CorpusReader();

        // Act
        List<CorpusRecord> records = await ReadAllAsync(_temp.Path, reader);

        // Assert
        records.Select(record => record.SourceName).Distinct().ShouldBe(["Patient.ndjson", "corpus.zip/export/Patient.ndjson"]);
        records.Count.ShouldBe(5);
        reader.IgnoredFiles.ShouldBe(4);
    }

    [Theory]
    [InlineData("../evil.ndjson")]
    [InlineData("a/../../evil.ndjson")]
    [InlineData("/rooted.ndjson")]
    [InlineData("C:/drive.ndjson")]
    [InlineData("a\\..\\evil.ndjson")]
    public async Task GivenAnEntryNameOutsideTheArchive_WhenRead_ThenRejected(string name)
    {
        // Arrange
        string input = Write("corpus.zip", Zip(CompressionLevel.Optimal, (name, Lines(1))));

        // Act
        var exception = await Should.ThrowAsync<InvalidDataException>(() => ReadAllAsync(input));

        // Assert
        exception.Message.ShouldStartWith("corpus.zip/");
        exception.Message.ShouldContain("outside the archive");
    }

    [Fact]
    public async Task GivenAControlCharacterInAnEntryName_WhenTheEntryIsNamed_ThenItIsEscaped()
    {
        // Arrange
        string input = Write("corpus.zip", Zip(CompressionLevel.Optimal, ("bad\u001B[2Jname.ndjson", Lines(1))));

        // Act
        List<CorpusRecord> records = await ReadAllAsync(input);

        // Assert
        records.Single().SourceName.ShouldBe("corpus.zip/bad\\u001B[2Jname.ndjson");
    }

    [Fact]
    public async Task GivenCancellationMidCorpus_WhenRead_ThenTheReadStops()
    {
        // Arrange: more than one read buffer of lines, so reading continues after the first record.
        string input = Write("Patient.ndjson", Lines(20_000));
        using var cancellation = new CancellationTokenSource();
        var reader = new CorpusReader();

        // Act
        Func<Task> read = async () =>
        {
            await foreach (CorpusRecord _ in reader.ReadAsync(input, cancellation.Token))
            {
                await cancellation.CancelAsync();
            }
        };

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(read);
        reader.Records.ShouldBeLessThan(20_000);
    }

    private static byte[] Lines(int count) =>
        Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, count).Select(i => $"{{\"resourceType\":\"Patient\",\"id\":\"p{i}\"}}\n")));

    private static byte[] Gzip(byte[] plain)
    {
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(plain);
        }

        return compressed.ToArray();
    }

    private static byte[] Zip(CompressionLevel level, params (string Name, byte[] Data)[] entries)
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] data) in entries)
            {
                using Stream entry = archive.CreateEntry(name, level).Open();
                entry.Write(data);
            }
        }

        return bytes.ToArray();
    }

    private static int IndexOfSignature(byte[] data, byte[] signature, int occurrence)
    {
        int found = 0;
        for (int i = 0; i + signature.Length <= data.Length; i++)
        {
            if (data.AsSpan(i, signature.Length).SequenceEqual(signature) && ++found == occurrence)
            {
                return i;
            }
        }

        throw new InvalidOperationException("Signature not found.");
    }

    private static async Task<List<CorpusRecord>> ReadAllAsync(string input, CorpusReader? reader = null)
    {
        List<CorpusRecord> records = [];
        await foreach (CorpusRecord record in (reader ?? new CorpusReader()).ReadAsync(input, CancellationToken.None))
        {
            records.Add(record with { Json = record.Json.ToArray() });
        }

        return records;
    }

    // Writes under the temp directory and returns the file's path.
    private string Write(string relativePath, byte[] content)
    {
        string path = Path.Combine(_temp.Path, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }
}
