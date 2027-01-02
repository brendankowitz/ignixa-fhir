namespace Ignixa.Skills;

/// <summary>Builds and runs a skill's own .NET projects in Release.</summary>
public static class DotNet
{
    /// <summary>Builds the one project in <paramref name="projectDirectory"/> and returns the path of its program.</summary>
    public static string Build(string projectDirectory)
    {
        string project = Directory.GetFiles(projectDirectory, "*.csproj") is [var only]
            ? only
            : throw new InvalidOperationException($"{projectDirectory} must hold one project.");
        if (Proc.Run("dotnet", ["build", project, "-c", "Release", "-v", "quiet", "--nologo", "-p:DisableGitVersion=true"]) != 0)
        {
            throw new NoAnswerException($"DID NOT RUN: the build of {Path.GetFileName(project)} failed.");
        }

        return Path.Combine(projectDirectory, "bin", "Release", "net10.0", Path.GetFileNameWithoutExtension(project) + ".dll");
    }

    public static int Exec(string program, IEnumerable<string> arguments, IReadOnlyDictionary<string, string>? environment = null) =>
        Proc.Run("dotnet", [program, .. arguments], new() { Environment = environment ?? ProcOptions.NoVariables });

    /// <summary>Builds and runs the project in <paramref name="projectDirectory"/>; an exit code not in <paramref name="answers"/> becomes 2.</summary>
    public static int Run(string projectDirectory, IEnumerable<string> arguments, params int[] answers) =>
        Skill.Answer(Exec(Build(projectDirectory), arguments), answers);
}
