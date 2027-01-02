namespace Ignixa.Skills;

/// <summary>
/// Runs a skill program that hosts the built Ignixa.Web on a SQL Server. It receives the web output directory, a work
/// directory and the arguments, and TEST_SQL_CONNECTION_STRING: the one set, or a throwaway server's.
/// </summary>
public static class ServerProgram
{
    public static int Run(string root, string skill, string project, string work, IEnumerable<string> arguments)
    {
        string program = DotNet.Build(Path.Combine(skill, project));
        string workDirectory = Path.Combine(skill, ".scratch", work);
        Directories.Reset(workDirectory);
        using Teardown blobs = new(() => Directories.Delete(Path.Combine(workDirectory, "blobs")));
        return SqlContainer.Provide(
            "TEST_SQL_CONNECTION_STRING",
            string.Empty,
            utf8Collation: true,
            attempts: 12,
            environment => DotNet.Exec(program, [WebDirectory(root), workDirectory, .. arguments], environment));
    }

    private static string WebDirectory(string root)
    {
        string output = Path.Combine(root, "src", "Application", "Ignixa.Web", "bin", "Release", "net10.0");
        return File.Exists(Path.Combine(output, "Ignixa.Web.dll"))
            ? output
            : throw new NoAnswerException($"No Ignixa.Web.dll in {output}.");
    }
}
