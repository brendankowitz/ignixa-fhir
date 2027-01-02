using System.Xml.Linq;

namespace Ignixa.Skills;

/// <summary>
/// Runs a skill's replay tests on a SQL Server: the one TEST_SQL_CONNECTION_STRING names, or a throwaway one. Only failed
/// Shouldly assertions are violations; any other failure, such as a refused login while a server starts, is no answer.
/// </summary>
public static class TestReplay
{
    private static readonly XNamespace _trx = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
    private static readonly string[] IncompleteCounters = ["error", "timeout", "aborted", "passedButRunAborted", "disconnected", "notRunnable", "notExecuted", "inconclusive", "inProgress", "pending"];

    /// <summary>Prints the lines of the test log that <paramref name="shows"/> selects. Exit 0: every test passed. Exit 1: some failed an assertion.</summary>
    public static int Run(string skill, IEnumerable<string> arguments, Func<string, bool> shows)
    {
        string project = Path.Combine(skill, "replay");
        DotNet.Build(project);
        return SqlContainer.Provide(
            "TEST_SQL_CONNECTION_STRING",
            string.Empty,
            utf8Collation: true,
            attempts: 6,
            environment => Test(skill, project, arguments, shows, environment));
    }

    private static int Test(
        string skill,
        string project,
        IEnumerable<string> arguments,
        Func<string, bool> shows,
        IReadOnlyDictionary<string, string> environment)
    {
        string log = Path.Combine(skill, ".scratch", "replay.log");
        string results = Path.Combine(skill, ".scratch", "replay-results");
        Directories.Reset(results);
        int status;
        using (StreamWriter writer = new(log))
        {
            status = Proc.Run(
                "dotnet",
                [
                    "test", project, "-c", "Release", "--no-build", "--nologo", "-p:DisableGitVersion=true",
                    "--logger", "console;verbosity=detailed", "--logger", "trx;LogFileName=replay.trx", "--results-directory", results,
                    .. arguments,
                ],
                new() { Environment = environment, Output = writer, Errors = writer });
        }

        string[] shown = [.. File.ReadLines(log).Where(shows)];
        Lines.Print(shown);
        string trx = Path.Combine(results, "replay.trx");
        if (shown.Length == 0 || !File.Exists(trx))
        {
            throw new NoAnswerException($"The replay gave no results; read {log}.");
        }

        return Classify(XDocument.Load(trx), status, log);
    }

    private static int Classify(XDocument document, int status, string log)
    {
        XElement? summary = document.Root?.Element(_trx + "ResultSummary");
        if (summary?.Element(_trx + "Counters") is not { } counters || (int?)counters.Attribute("executed") is not > 0)
        {
            throw new NoAnswerException($"No replay test ran; read {log}.");
        }

        // A host crash can leave a Failed summary with zero aborts. xUnit also logs each failed test as a run error.
        string? outcome = (string?)summary.Attribute("outcome");
        bool runError = summary.Descendants(_trx + "RunInfo").Any(info =>
            (string?)info.Attribute("outcome") == "Error" && !IsTestFailure(info.Element(_trx + "Text")?.Value));
        if (runError || IncompleteCounters.Any(key => (int?)counters.Attribute(key) > 0)
            || (status == 0 ? outcome is not ("Completed" or "Passed") || (int?)counters.Attribute("failed") != 0 : outcome != "Failed"))
        {
            throw new NoAnswerException($"The replay did not finish, so this is no answer; read {log}.");
        }

        if (status == 0)
        {
            return 0;
        }

        string[] failures =
        [
            .. document.Descendants(_trx + "UnitTestResult")
                .Where(result => (string?)result.Attribute("outcome") == "Failed")
                .Select(result => (string?)result.Element(_trx + "Output")?.Element(_trx + "ErrorInfo")?.Element(_trx + "Message") ?? string.Empty),
        ];
        return failures.Length > 0 && failures.Length == (int?)counters.Attribute("failed")
            && failures.All(message => message.StartsWith("Shouldly.ShouldAssertException", StringComparison.Ordinal))
            ? 1
            : throw new NoAnswerException($"A replay failed without failing an assertion, so this is no answer; read {log}.");
    }

    private static bool IsTestFailure(string? text) =>
        text?.StartsWith("[xUnit.net ", StringComparison.Ordinal) == true && text.EndsWith(" [FAIL]", StringComparison.Ordinal);
}
