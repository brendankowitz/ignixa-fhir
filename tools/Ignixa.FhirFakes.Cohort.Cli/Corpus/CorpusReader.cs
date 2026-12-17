// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using Ignixa.FhirFakes.Cohort.Learning;

namespace Ignixa.FhirFakes.Cohort.Cli.Corpus;

/// <summary>
/// Reads a corpus of NDJSON lines for <see cref="ModelLearner"/>: a directory (walked recursively), a zip archive (every
/// entry, at any folder depth), or a single <c>.ndjson</c> or <c>.ndjson.gz</c> file. Files and entries are read in
/// ordinal order of their relative path; <c>.ndjson</c> files are read as UTF-8 lines and <c>.ndjson.gz</c> files
/// decompressed and checked whole (<see cref="CheckedGzipStream"/>); zip archives found in a directory are read like the
/// directory; every other file or entry, archives inside archives, and macOS archiver metadata (<c>__MACOSX/</c> folders,
/// <c>._*</c> AppleDouble files) is skipped and counted in <see cref="IgnoredFiles"/>. Extensions match
/// case-insensitively.
/// </summary>
/// <remarks>
/// <para>Integrity: every zip entry's data is checked against the CRC-32 and length its archive records
/// (<see cref="CheckedZipEntryStream"/>), and the entries listed against the count in the archive's end-of-central-directory
/// record, so a corrupt archive fails rather than yielding altered or missing records. An archive with an entry name that is
/// absolute, drive-rooted or climbs with <c>..</c> is refused.</para>
/// <para>Each record's <see cref="CorpusRecord.SourceName"/> is its path relative to the input, with <c>/</c> separators:
/// for a directory input <c>sub/Observation.ndjson</c>, for a zip <c>corpus.zip/export/Observation.ndjson.gz</c>, for a
/// file its name; control characters in names appear as <c>\uXXXX</c>. It never holds the input's own location, and
/// neither does any error. Line numbers are 1-based and count every line; a leading UTF-8 byte order mark and a line's
/// trailing <c>\r</c> are dropped, and blank lines (spaces, tabs) are skipped and counted in
/// <see cref="EmptyLines"/>.</para>
/// <para>A record's bytes are valid only until the enumeration moves on. Errors name the source: a malformed file or
/// entry throws <see cref="InvalidDataException"/> (and an unreadable one <see cref="IOException"/>) whose message starts
/// with <c>&lt;source&gt;: </c>, or with <c>&lt;source&gt;:&lt;line&gt;: </c> for a line longer than
/// <see cref="MaxLineBytes"/>. Not thread-safe.</para>
/// </remarks>
internal sealed class CorpusReader
{
    /// <summary>The longest line read; a longer one is an error rather than unbounded memory.</summary>
    public const int MaxLineBytes = 64 * 1024 * 1024;

    private const int InitialBufferBytes = 64 * 1024;

    // An end-of-central-directory record without its comment.
    private const int EndOfCentralDirectoryLength = 22;

    private static readonly byte[] ByteOrderMark = [0xEF, 0xBB, 0xBF];
    private static readonly byte[] EndOfCentralDirectory = [0x50, 0x4B, 0x05, 0x06];

    private enum FileKind
    {
        Other,
        Ndjson,
        GzipNdjson,
        Zip,
    }

    /// <summary>The NDJSON files and entries read.</summary>
    public long Files { get; private set; }

    /// <summary>Files and entries skipped for their extension.</summary>
    public long IgnoredFiles { get; private set; }

    /// <summary>Blank lines skipped.</summary>
    public long EmptyLines { get; private set; }

    /// <summary>Records yielded.</summary>
    public long Records { get; private set; }

    /// <summary>Reads every record under <paramref name="path"/>, a directory, a zip archive or an NDJSON file.</summary>
    /// <exception cref="FileNotFoundException"><paramref name="path"/> does not exist.</exception>
    /// <exception cref="InvalidDataException">A file, entry or line is malformed, an archive is corrupt or names an entry
    /// outside itself, or <paramref name="path"/> is a file of another type.</exception>
    /// <exception cref="IOException">A file cannot be read or the directory listed.</exception>
    public async IAsyncEnumerable<CorpusRecord> ReadAsync(string path, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (Directory.Exists(path))
        {
            string root = Path.GetFullPath(path);
            foreach (string relative in ListFiles(root))
            {
                if (IsArchiverMetadata(relative))
                {
                    IgnoredFiles++;
                    continue;
                }

                await foreach (CorpusRecord record in ReadFileAsync(Path.Combine(root, relative), Escape(relative), cancellationToken))
                {
                    yield return record;
                }
            }
        }
        else if (File.Exists(path))
        {
            string name = Escape(Path.GetFileName(path));
            if (KindOf(name) == FileKind.Other)
            {
                throw new InvalidDataException($"{name}: the input must be a directory, a .zip archive, or a .ndjson or .ndjson.gz file.");
            }

            await foreach (CorpusRecord record in ReadFileAsync(path, name, cancellationToken))
            {
                yield return record;
            }
        }
        else
        {
            string name = Escape(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)));
            throw new FileNotFoundException($"--input {name}: no such file or directory.", name);
        }
    }

    private static FileKind KindOf(string name) =>
        name.EndsWith(".ndjson", StringComparison.OrdinalIgnoreCase) ? FileKind.Ndjson
        : name.EndsWith(".ndjson.gz", StringComparison.OrdinalIgnoreCase) ? FileKind.GzipNdjson
        : name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? FileKind.Zip
        : FileKind.Other;

    private static bool IsBlank(ReadOnlySpan<byte> line) => !line.ContainsAnyExcept((byte)' ', (byte)'\t', (byte)'\r');

    // macOS archivers add a __MACOSX folder and ._ AppleDouble files beside the real ones; neither holds records.
    private static bool IsArchiverMetadata(string relative)
    {
        string[] segments = relative.Split('/');
        return segments.Contains("__MACOSX", StringComparer.Ordinal) || segments[^1].StartsWith("._", StringComparison.Ordinal);
    }

    // An absolute, drive-rooted or climbing name: nothing is extracted, but such an archive is not trusted to be a corpus.
    private static bool PointsOutside(string name) =>
        name.StartsWith('/') || (name.Length >= 2 && char.IsAsciiLetter(name[0]) && name[1] == ':') || name.Split('/').Contains("..", StringComparer.Ordinal);

    // Names come from the file system or an archive, so control characters are shown as \uXXXX rather than written out.
    private static string Escape(string name)
    {
        if (!name.Any(char.IsControl))
        {
            return name;
        }

        var escaped = new StringBuilder(name.Length + 16);
        foreach (char c in name)
        {
            escaped.Append(char.IsControl(c) ? string.Create(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}") : c.ToString());
        }

        return escaped.ToString();
    }

    // Every file under root as a relative path with '/' separators, in ordinal order. Failures name no local path.
    private static string[] ListFiles(string root)
    {
        try
        {
            return
            [
                .. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Select(file => Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'))
                    .Order(StringComparer.Ordinal),
            ];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"--input: the directory could not be listed ({exception.GetType().Name}).", exception);
        }
    }

    private static FileStream Open(string fullPath, string source)
    {
        try
        {
            return new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"{source}: could not open the file ({exception.GetType().Name}).", exception);
        }
    }

    private static ZipArchive OpenZip(string fullPath, string source)
    {
        try
        {
            return ZipFile.OpenRead(fullPath);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"{source}: not a readable zip archive ({exception.Message})", exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"{source}: could not open the archive ({exception.GetType().Name}).", exception);
        }
    }

    // The archive's entries, checked against the count its end-of-central-directory record holds: a corrupt directory
    // header can make the platform's reader stop early and list fewer entries, or none, without an error.
    private static ZipArchiveEntry[] EntriesOf(ZipArchive archive, string fullPath, string source)
    {
        ZipArchiveEntry[] entries;
        try
        {
            entries = [.. archive.Entries];
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"{source}: not a readable zip archive ({exception.Message})", exception);
        }

        (int? recorded, long length) = RecordedEntryCount(fullPath, source);
        if (recorded is { } count && count != entries.Length)
        {
            throw new InvalidDataException(
                string.Create(CultureInfo.InvariantCulture, $"{source}: the archive is corrupt: its directory records {count} entries but {entries.Length} can be read."));
        }

        // Only when the count cannot be read: an archive whose end record says it is empty may still carry a comment.
        if (recorded is null && entries.Length == 0 && length > EndOfCentralDirectoryLength)
        {
            throw new InvalidDataException($"{source}: the archive is corrupt: it holds data but no entry can be read.");
        }

        return entries;
    }

    // The total entry count of the archive's end-of-central-directory record (null when it is a Zip64 placeholder or the
    // record is not found), and the archive's length.
    private static (int? Count, long Length) RecordedEntryCount(string fullPath, string source)
    {
        try
        {
            using var file = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = file.Length;
            int tailLength = (int)Math.Min(length, EndOfCentralDirectoryLength + ushort.MaxValue);
            var tail = new byte[tailLength];
            file.Seek(length - tailLength, SeekOrigin.Begin);
            file.ReadExactly(tail);
            for (int i = tailLength - EndOfCentralDirectoryLength; i >= 0; i--)
            {
                // The record whose comment runs exactly to the end of the file.
                if (tail.AsSpan(i, 4).SequenceEqual(EndOfCentralDirectory)
                    && BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20)) == tailLength - i - EndOfCentralDirectoryLength)
                {
                    ushort count = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 10));
                    return (count == ushort.MaxValue ? null : count, length);
                }
            }

            return (null, length);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"{source}: could not read the archive ({exception.GetType().Name}).", exception);
        }
    }

    private static CheckedZipEntryStream OpenEntry(ZipArchiveEntry entry, string source)
    {
        try
        {
            return new CheckedZipEntryStream(entry.Open(), entry.Crc32, entry.Length);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"{source}: the archive entry cannot be read ({exception.Message})", exception);
        }
    }

    private static async ValueTask<int> ReadChunkAsync(Stream stream, Memory<byte> buffer, string source, CancellationToken cancellationToken)
    {
        try
        {
            return await stream.ReadAsync(buffer, cancellationToken);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"{source}: {exception.Message}", exception);
        }
        catch (IOException exception)
        {
            throw new IOException($"{source}: could not read the file ({exception.GetType().Name}).", exception);
        }
    }

    private async IAsyncEnumerable<CorpusRecord> ReadFileAsync(string fullPath, string source, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        FileKind kind = KindOf(source);
        if (kind == FileKind.Zip)
        {
            using ZipArchive archive = OpenZip(fullPath, source);
            (string Name, ZipArchiveEntry Entry)[] entries =
            [
                .. EntriesOf(archive, fullPath, source)
                    .Select(entry => (Name: entry.FullName.Replace('\\', '/'), Entry: entry))
                    .OrderBy(entry => entry.Name, StringComparer.Ordinal),
            ];
            if (entries.FirstOrDefault(entry => PointsOutside(entry.Name)) is { Entry: not null } outside)
            {
                throw new InvalidDataException(
                    $"{source}/{Escape(outside.Name)}: the entry name points outside the archive (absolute, drive-rooted or with '..'), so the archive is refused.");
            }

            foreach ((string name, ZipArchiveEntry entry) in entries)
            {
                if (name.EndsWith('/'))
                {
                    continue;
                }

                string entrySource = $"{source}/{Escape(name)}";
                FileKind entryKind = KindOf(name);
                if (entryKind is FileKind.Other or FileKind.Zip || IsArchiverMetadata(name))
                {
                    IgnoredFiles++;
                    continue;
                }

                Stream raw = OpenEntry(entry, entrySource);
                await using Stream stream = entryKind == FileKind.GzipNdjson ? new CheckedGzipStream(raw) : raw;
                await foreach (CorpusRecord record in ReadLinesAsync(stream, entrySource, cancellationToken))
                {
                    yield return record;
                }
            }
        }
        else if (kind == FileKind.Other)
        {
            IgnoredFiles++;
        }
        else
        {
            Stream raw = Open(fullPath, source);
            await using Stream stream = kind == FileKind.GzipNdjson ? new CheckedGzipStream(raw) : raw;
            await foreach (CorpusRecord record in ReadLinesAsync(stream, source, cancellationToken))
            {
                yield return record;
            }
        }
    }

    private async IAsyncEnumerable<CorpusRecord> ReadLinesAsync(Stream stream, string source, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Files++;
        byte[] buffer = new byte[InitialBufferBytes];
        int start = 0;
        int end = 0;
        long line = 0;
        bool endOfStream = false;
        while (true)
        {
            int newline = buffer.AsSpan(start, end - start).IndexOf((byte)'\n');
            if (newline < 0 && !endOfStream)
            {
                if (start > 0)
                {
                    buffer.AsSpan(start, end - start).CopyTo(buffer);
                    end -= start;
                    start = 0;
                }

                if (end == buffer.Length)
                {
                    if (buffer.Length >= MaxLineBytes)
                    {
                        throw new InvalidDataException($"{source}:{line + 1}: the line is longer than {MaxLineBytes / (1024 * 1024)} MiB.");
                    }

                    Array.Resize(ref buffer, Math.Min(buffer.Length * 2, MaxLineBytes));
                }

                int read = await ReadChunkAsync(stream, buffer.AsMemory(end), source, cancellationToken);
                endOfStream = read == 0;
                end += read;
                continue;
            }

            if (newline < 0 && start == end)
            {
                yield break;
            }

            int lineEnd = newline < 0 ? end : start + newline;
            ReadOnlyMemory<byte> content = buffer.AsMemory(start, lineEnd - start);
            start = newline < 0 ? end : lineEnd + 1;
            line++;
            if (line == 1 && content.Span.StartsWith(ByteOrderMark))
            {
                content = content[ByteOrderMark.Length..];
            }

            if (IsBlank(content.Span))
            {
                EmptyLines++;
                continue;
            }

            if (content.Span[^1] == (byte)'\r')
            {
                content = content[..^1];
            }

            Records++;
            yield return new CorpusRecord(source, line, content);
        }
    }
}
