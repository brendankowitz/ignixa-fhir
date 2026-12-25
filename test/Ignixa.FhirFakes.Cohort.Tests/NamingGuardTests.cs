// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests;

/// <summary>
/// The tokens that would identify the reference corpus must stay off every cohort deliverable and the pages that introduce
/// it, file contents and file and directory names alike, with no exception. The repository holds neither the tokens nor
/// any digest of them: the real check reads a private denylist at test time from the file named by
/// <c>COHORT_NAMING_DENYLIST</c> and is skipped when it is not supplied. Everything else here (the matcher, the scan scope
/// and synthetic fixtures through the same matcher) always runs. A failure names the file, the line and the denylist entry
/// number, with any matching token in the path redacted, so it never discloses a token; a file that cannot be read is
/// reported by its redacted path and the exception's type alone, since the exception's message can repeat the path.
/// </summary>
/// <remarks>
/// Text is lower-cased and cut into maximal runs of <c>[a-z0-9]</c>; each run is also cut where the original text turns
/// from lower to upper case, where an upper-case run gives way to a capitalised word, and between letters and digits.
/// Every run, every such piece, and every pair of adjacent pieces joined (so a name split by a space, a hyphen, a line
/// break or camel case still matches) is looked up. A longer run that merely contains a denied token, such as a longer
/// number, does not match.
/// </remarks>
public class NamingGuardTests
{
    private const string DenylistVariable = "COHORT_NAMING_DENYLIST";

    // Every file under this directory whose name mentions the cohort, whatever its extension and depth, ships a benchmark.
    private const string BenchmarkDirectory = "bench/Ignixa.Benchmarks";

    // Every directory that ships or documents the cohort generator or the library it builds on, relative to the repo root.
    private static readonly string[] ScannedDirectories =
    [
        "src/Core/Ignixa.FhirFakes.Cohort",
        "src/Core/Ignixa.FhirFakes",
        "tools/Ignixa.FhirFakes.Cohort.Cli",
        "tools/Ignixa.FhirFakes.Cli",
        "test/Ignixa.FhirFakes.Cohort.Tests",
        "test/Ignixa.FhirFakes.Cohort.Cli.Tests",
        "test/Ignixa.FhirFakes.Tests",
        "test/Ignixa.FhirFakes.Cli.Tests",
        "test/Shared",
        "docs/features/fhir-faker",
    ];

    // Single files that ship, document or introduce the generator, each of which must exist and be scanned.
    private static readonly string[] ScannedFiles =
    [
        "README.md",
        "src/Core/README.md",
        "src/Core/Ignixa.Serialization/SourceNodes/SchemaAwareElement.cs",
        "test/Ignixa.Api.E2ETests/CohortImportSmokeTests.cs",
        "docs/features/readme.md",
        "docs/site/docs/core-sdk/fhir-fakes.md",
        "docs/site/docs/core-sdk/fhir-fakes-cohorts.md",
    ];

    // Shared files outside the deliverables that this branch changes to wire the generator in; each must exist and be scanned.
    private static readonly string[] SharedIntegrationFiles =
    [
        ".gitattributes",
        "All.sln",
        "bench/Ignixa.Benchmarks/Ignixa.Benchmarks.csproj",
        "docs/site/sidebars.js",
        "test/Ignixa.Api.E2ETests/Ignixa.Api.E2ETests.csproj",
    ];

    // Only content reads are restricted by extension; every path is checked whatever its extension.
    private static readonly string[] TextExtensions =
        [".cs", ".csproj", ".gitattributes", ".js", ".json", ".md", ".ndjson", ".sln", ".txt", ".yml", ".yaml"];

    // Synthetic denylists for the matcher's own tests; never real entries.
    private static readonly IReadOnlyDictionary<string, int> Synthetic = ParseDenylist(["zebrafish"]);

    private static readonly IReadOnlyDictionary<string, int> SyntheticNumber = ParseDenylist(["24681357"]);

    public static TheoryData<string> RequiredPaths() => [.. ScannedFiles, .. ScannedDirectories];

    [SkippableFact]
    public void GivenThePrivateDenylist_WhenDeliverablesScanned_ThenNoDeniedTokenAnywhere()
    {
        // Arrange
        string? denylistPath = Environment.GetEnvironmentVariable(DenylistVariable);
        Skip.If(
            string.IsNullOrWhiteSpace(denylistPath),
            $"The private naming denylist was not supplied; set {DenylistVariable} to its path to run this check.");
        IReadOnlyDictionary<string, int> denylist = ParseDenylist(File.ReadAllLines(denylistPath!));
        string root = RepoRoot.Find();

        // Act
        List<string> offences =
        [
            .. DeliverableDirectories(root).SelectMany(directory => PathOffences(directory, denylist)),
            .. DeliverableFiles(root).SelectMany(file => FileOffences(file, () => File.ReadAllText(Path.Combine(root, file)), denylist)),
        ];

        // Assert
        offences.ShouldBeEmpty("Cohort deliverables must refer to the source dataset only as \"the reference corpus\".");
    }

    [Fact]
    public void GivenCohortDeliverables_WhenListed_ThenTheScanCoversThem()
    {
        // Arrange
        string root = RepoRoot.Find();

        // Act
        string[] files = [.. DeliverableFiles(root)];

        // Assert
        files.Count(IsText).ShouldBeGreaterThan(500, "Expected the cohort deliverables to scan; scan paths may be wrong.");
        DeliverableDirectories(root).ShouldNotBeEmpty();
    }

    [Theory]
    [MemberData(nameof(RequiredPaths))]
    public void GivenARequiredPath_WhenDeliverablesListed_ThenItExistsAndIsScanned(string path)
    {
        // Arrange
        string root = RepoRoot.Find();

        // Act
        string[] read = [.. DeliverableFiles(root).Where(IsText)];

        // Assert
        if (ScannedDirectories.Contains(path, StringComparer.Ordinal))
        {
            Directory.Exists(Path.Combine(root, path)).ShouldBeTrue(path);
            read.ShouldContain(file => file.StartsWith(path + "/", StringComparison.Ordinal), path);
        }
        else
        {
            File.Exists(Path.Combine(root, path)).ShouldBeTrue(path);
            read.ShouldContain(path);
        }
    }

    [Fact]
    public void GivenTheScanScope_WhenListed_ThenEveryRootAndSharedIntegrationFileIsEnumerated()
    {
        // Arrange
        string root = RepoRoot.Find();

        // Act
        string[] files = [.. DeliverableFiles(root)];

        // Assert
        foreach (string directory in ScannedDirectories.Append(BenchmarkDirectory))
        {
            files.ShouldContain(file => file.StartsWith(directory + "/", StringComparison.Ordinal), directory);
        }

        foreach (string file in SharedIntegrationFiles)
        {
            files.ShouldContain(file, file);
            IsText(file).ShouldBeTrue(file);
        }
    }

    [Theory]
    [InlineData("A line naming zebrafish.\n", 1)]
    [InlineData("first\nA line naming ZebraFish.\n", 2)]
    [InlineData("first\nthe Zebra Fish here\n", 2)]
    [InlineData("first\nthe Zebra-\nfish campus\n", 2)]
    [InlineData("var zebrafishLoader = 1;\n", 1)]
    [InlineData("var loaderZebrafish = 1;\n", 1)]
    [InlineData("var ZEBRAFISHFixture = 1;\n", 1)]
    [InlineData("zebrafish42 and zebra_fish\n", 1)]
    public void GivenTextWithASyntheticDeniedToken_WhenScanned_ThenItsLineAndEntryAreReportedWithoutThePlaintext(string text, int line)
    {
        // Act
        List<string> offences = [.. FileOffences("docs/synthetic.md", () => text, Synthetic)];

        // Assert
        offences.ShouldNotBeEmpty();
        offences[0].ShouldBe($"docs/synthetic.md: line {line}: denylist entry 1");
        offences.ShouldAllBe(offence => !offence.Contains("zebra", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("a zebrafishery and an azebrafish\n")]
    [InlineData("zebra and then fish are not adjacent\n")]
    [InlineData("a clean line\n")]
    public void GivenTextWithoutTheSyntheticToken_WhenScanned_ThenNothingIsReported(string text) =>
        FileOffences("docs/synthetic.md", () => text, Synthetic).ShouldBeEmpty();

    [Fact]
    public void GivenALongerNumberContainingADeniedNumber_WhenScanned_ThenNotReported()
    {
        // Act / Assert
        FileOffences("Synthetic.cs", () => "long a = 1246813579;\n", SyntheticNumber).ShouldBeEmpty();
        FileOffences("Synthetic.cs", () => "long a = 24681357;\n", SyntheticNumber).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("test/Zebrafish/ZebraFishFixture.cs", "test/<redacted>/<redacted>Fixture.cs")]
    [InlineData("test/ZEBRAFISHFixture.cs", "test/<redacted>Fixture.cs")]
    [InlineData("docs/assets/zebrafish.png", "docs/assets/<redacted>.png")]
    [InlineData("docs/24681357/clean.md", "docs/<redacted>/clean.md")]
    public void GivenAPathWithASyntheticDeniedToken_WhenScanned_ThenReportedWithTheTokenRedacted(string path, string shown)
    {
        // Arrange
        IReadOnlyDictionary<string, int> denylist = ParseDenylist(["24681357", "zebrafish"]);
        int entry = path.Contains("24681357", StringComparison.Ordinal) ? 1 : 2;

        // Act
        string offence = FileOffences(path, () => "// clean\n", denylist).ShouldHaveSingleItem();

        // Assert
        offence.ShouldBe($"{shown}: file name: denylist entry {entry}");
    }

    [Fact]
    public void GivenANonTextFile_WhenScanned_ThenItsNameIsCheckedButItsContentIsNotRead()
    {
        // Act
        string offence = FileOffences(
            "docs/assets/zebrafish.bin",
            () => throw new InvalidOperationException("A non-text file must not be read."),
            Synthetic).ShouldHaveSingleItem();

        // Assert
        offence.ShouldBe("docs/assets/<redacted>.bin: file name: denylist entry 1");
    }

    [Fact]
    public void GivenADirectoryNameWithASyntheticDeniedToken_WhenScanned_ThenReportedWithTheTokenRedacted() =>
        PathOffences("docs/Zebra-Fish", Synthetic).ShouldHaveSingleItem().ShouldBe("docs/<redacted>: file name: denylist entry 1");

    [Fact]
    public void GivenAFileThatFailsToRead_WhenScanned_ThenTheFailureNamesTheRedactedPathAndTypeWithoutTheMessage()
    {
        // Act: a file whose name holds a denied token vanishes between enumeration and read.
        List<string> offences =
        [
            .. FileOffences(
                "docs/zebrafish.md",
                () => throw new FileNotFoundException("Could not find file 'C:\\repo\\docs\\zebrafish.md'.", "C:\\repo\\docs\\zebrafish.md"),
                Synthetic),
        ];

        // Assert
        offences.ShouldBe(["docs/<redacted>.md: file name: denylist entry 1", "docs/<redacted>.md: read failed: FileNotFoundException"]);
        offences.ShouldAllBe(offence => !offence.Contains("zebra", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void GivenADenylistFileWithCommentsAndBlankLines_WhenParsed_ThenEntriesAreNumberedInOrder()
    {
        // Act
        IReadOnlyDictionary<string, int> denylist = ParseDenylist(["# private", "", "  zebrafish  ", "24681357 # trailing", "#"]);

        // Assert
        denylist.Count.ShouldBe(2);
        denylist["zebrafish"].ShouldBe(1);
        denylist["24681357"].ShouldBe(2);
    }

    [Theory]
    [InlineData("ZebraFish")]
    [InlineData("zebra fish")]
    [InlineData("zebra-fish")]
    public void GivenADenylistLineThatIsNotOneLowerCaseToken_WhenParsed_ThenItFailsWithoutThePlaintext(string line)
    {
        // Act
        InvalidDataException failure = Should.Throw<InvalidDataException>(() => ParseDenylist(["# private", line]));

        // Assert
        failure.Message.ShouldBe($"{DenylistVariable} line 2 is not one lower-case [a-z0-9] token.");
    }

    [Fact]
    public void GivenADenylistFileWithNoEntries_WhenParsed_ThenItFails() =>
        Should.Throw<InvalidDataException>(() => ParseDenylist(["# nothing here", ""]));

    // Token to 1-based entry number. One token per line; '#' starts a comment; blank lines are ignored.
    private static IReadOnlyDictionary<string, int> ParseDenylist(IReadOnlyList<string> lines)
    {
        var entries = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < lines.Count; i++)
        {
            int comment = lines[i].IndexOf('#', StringComparison.Ordinal);
            string token = (comment < 0 ? lines[i] : lines[i][..comment]).Trim();
            if (token.Length == 0)
            {
                continue;
            }

            if (!token.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c)))
            {
                throw new InvalidDataException($"{DenylistVariable} line {i + 1} is not one lower-case [a-z0-9] token.");
            }

            entries.TryAdd(token, entries.Count + 1);
        }

        return entries.Count > 0 ? entries : throw new InvalidDataException($"{DenylistVariable} names a denylist with no entries.");
    }

    // A file's path offences whatever its extension, then (for a text file only) one per line a denied token starts on, or
    // one read failure naming only the redacted path and the exception type, whose message could repeat a denied token.
    private static IEnumerable<string> FileOffences(string relativePath, Func<string> read, IReadOnlyDictionary<string, int> denylist)
    {
        List<string> offences = [.. PathOffences(relativePath, denylist)];
        if (!IsText(relativePath))
        {
            return offences;
        }

        string shown = Redacted(relativePath, denylist);
        string text;
        try
        {
            text = read();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            offences.Add($"{shown}: read failed: {failure.GetType().Name}");
            return offences;
        }

        offences.AddRange(
            Matches(text, denylist)
                .Select(match => (match.Line, match.Entry))
                .Distinct()
                .Select(match => $"{shown}: line {match.Line}: denylist entry {match.Entry}"));
        return offences;
    }

    // One offence per distinct denylist entry in the path.
    private static IEnumerable<string> PathOffences(string relativePath, IReadOnlyDictionary<string, int> denylist)
    {
        string shown = Redacted(relativePath, denylist);
        return Matches(relativePath, denylist)
            .Select(match => match.Entry)
            .Distinct()
            .Select(entry => $"{shown}: file name: denylist entry {entry}");
    }

    // Every denied token in text: its line, the span it covers and its denylist entry.
    private static IEnumerable<(int Line, int Start, int End, int Entry)> Matches(string text, IReadOnlyDictionary<string, int> denylist)
    {
        List<Piece> pieces = [.. Pieces(text)];
        for (int i = 0; i < pieces.Count; i++)
        {
            Piece piece = pieces[i];
            if (denylist.TryGetValue(piece.Text, out int entry))
            {
                yield return (piece.Line, piece.Start, piece.End, entry);
            }

            if (i + 1 < pieces.Count && denylist.TryGetValue(piece.Text + pieces[i + 1].Text, out int joined))
            {
                yield return (piece.Line, piece.Start, pieces[i + 1].End, joined);
            }

            if (piece.RunEnd > piece.End && piece.Start == piece.RunStart
                && denylist.TryGetValue(AsciiLower(text.AsSpan(piece.RunStart, piece.RunEnd - piece.RunStart)), out int whole))
            {
                yield return (piece.Line, piece.RunStart, piece.RunEnd, whole);
            }
        }
    }

    // The pieces of text in order: maximal [a-z0-9] runs of the lower-cased text, cut at the case and letter-digit
    // boundaries of the original. Each piece knows the run it came from.
    private static IEnumerable<Piece> Pieces(string text)
    {
        int line = 1;
        int i = 0;
        while (i < text.Length)
        {
            if (!IsWord(text[i]))
            {
                line += text[i] == '\n' ? 1 : 0;
                i++;
                continue;
            }

            int runStart = i;
            int runEnd = i;
            while (runEnd < text.Length && IsWord(text[runEnd]))
            {
                runEnd++;
            }

            int start = runStart;
            for (int j = runStart + 1; j <= runEnd; j++)
            {
                if (j == runEnd || IsBoundary(text, j))
                {
                    yield return new Piece(AsciiLower(text.AsSpan(start, j - start)), line, start, j, runStart, runEnd);
                    start = j;
                }
            }

            i = runEnd;
        }
    }

    private static bool IsWord(char c) => char.IsAsciiLetterOrDigit(c);

    // Pieces are ASCII letters and digits only, so per-character lower-casing is exact.
    private static string AsciiLower(ReadOnlySpan<char> word)
    {
        Span<char> lower = word.Length <= 256 ? stackalloc char[word.Length] : new char[word.Length];
        for (int i = 0; i < word.Length; i++)
        {
            lower[i] = char.IsAsciiLetterUpper(word[i]) ? (char)(word[i] | 0x20) : word[i];
        }

        return new string(lower);
    }

    // Whether a piece ends before text[at], which lies inside a word run: lower to upper ("fooBar"), the last capital of an
    // upper-case run that starts a capitalised word ("FOOBar"), or letter to digit and back.
    private static bool IsBoundary(string text, int at)
    {
        char previous = text[at - 1];
        char next = text[at];
        bool startsCapitalisedWord = char.IsAsciiLetterUpper(previous) && char.IsAsciiLetterUpper(next)
            && at + 1 < text.Length && char.IsAsciiLetterLower(text[at + 1]);
        return (char.IsAsciiLetterLower(previous) && char.IsAsciiLetterUpper(next))
            || startsCapitalisedWord
            || (char.IsAsciiDigit(previous) != char.IsAsciiDigit(next));
    }

    // The path with every span a denied token covers replaced, so a report never repeats one.
    private static string Redacted(string path, IReadOnlyDictionary<string, int> denylist)
    {
        List<(int Start, int End)> spans = [.. Matches(path, denylist).Select(match => (match.Start, match.End)).OrderBy(span => span.Start)];
        var redacted = new StringBuilder();
        int at = 0;
        foreach ((int start, int end) in spans)
        {
            if (end <= at)
            {
                continue;
            }

            redacted.Append(path, at, Math.Max(0, start - at)).Append("<redacted>");
            at = end;
        }

        return redacted.Append(path, at, path.Length - at).ToString();
    }

    private static IEnumerable<string> DeliverableDirectories(string root) =>
        ScannedDirectories
            .SelectMany(directory => Directory.EnumerateDirectories(Path.Combine(root, directory), "*", SearchOption.AllDirectories))
            .Select(directory => Path.GetRelativePath(root, directory).Replace('\\', '/'))
            .Where(relativePath => !IsBuildOutput(relativePath));

    private static IEnumerable<string> DeliverableFiles(string root)
    {
        foreach (string directory in ScannedDirectories)
        {
            foreach (string file in Directory.EnumerateFiles(Path.Combine(root, directory), "*", SearchOption.AllDirectories))
            {
                string relativePath = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (!IsBuildOutput(relativePath))
                {
                    yield return relativePath;
                }
            }
        }

        foreach (string file in ScannedFiles.Concat(SharedIntegrationFiles).Where(file => File.Exists(Path.Combine(root, file))))
        {
            yield return file;
        }

        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, BenchmarkDirectory), "*", SearchOption.AllDirectories))
        {
            string relativePath = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (!IsBuildOutput(relativePath) && Path.GetFileName(relativePath).Contains("cohort", StringComparison.OrdinalIgnoreCase))
            {
                yield return relativePath;
            }
        }
    }

    private static bool IsText(string relativePath) => TextExtensions.Contains(Path.GetExtension(relativePath), StringComparer.OrdinalIgnoreCase);

    private static bool IsBuildOutput(string relativePath) => relativePath.Split('/').Any(segment => segment is "bin" or "obj");

    // One piece of a word run: its lower-cased text, line, span, and the span of the run it belongs to.
    private sealed record Piece(string Text, int Line, int Start, int End, int RunStart, int RunEnd);
}
