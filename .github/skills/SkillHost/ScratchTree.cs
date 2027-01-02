namespace Ignixa.Skills;

/// <summary>
/// A copy of the working tree, tracked and untracked files but not ignored ones, under the skill's .scratch directory:
/// patches go there, never to the checkout.
/// </summary>
public sealed class ScratchTree : IDisposable
{
    private ScratchTree(string root, string skillDirectory)
    {
        Root = root;
        SkillDirectory = skillDirectory;
    }

    public string Root { get; }

    /// <summary>Gets the running skill's directory inside the copy.</summary>
    public string SkillDirectory { get; }

    /// <summary>Copies src, eng, build, the running skill, the top-level files, and <paramref name="paths"/>.</summary>
    public static ScratchTree Copy(params string[] paths)
    {
        string source = Skill.Root;
        string skill = Path.GetRelativePath(source, Skill.Here).Replace('\\', '/');
        string root = Path.Combine(Skill.Here, ".scratch", "tree");
        Directories.Reset(root);
        (int status, string files) = Proc.Capture(
            "git",
            ["-C", source, "ls-files", "-z", "-co", "--exclude-standard", "--", "src", "eng", "build", skill, .. paths, ":(glob)*"]);
        if (status != 0)
        {
            throw new NoAnswerException("git ls-files failed.");
        }

        foreach (string file in files.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            string from = Path.Combine(source, file);
            if (File.Exists(from))
            {
                string to = Path.Combine(root, file);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(from, to);
            }
        }

        return new(root, Path.Combine(root, skill));
    }

    public void Apply(string patch) => Git(["apply", patch], $"{Path.GetFileName(patch)} does not apply to the working tree.");

    public void Revert(string patch) => Git(["apply", "-R", patch], $"{Path.GetFileName(patch)} did not revert.");

    public void Dispose() => Directories.Delete(Root);

    private void Git(IEnumerable<string> arguments, string failure)
    {
        // The copy is inside the checkout; the ceiling keeps git from patching it as a subdirectory of the checkout's repository.
        ProcOptions options = new()
        {
            WorkingDirectory = Root,
            Environment = new Dictionary<string, string> { ["GIT_CEILING_DIRECTORIES"] = Path.GetDirectoryName(Root)! },
        };
        if (Proc.Run("git", arguments, options) != 0)
        {
            throw new NoAnswerException(failure);
        }
    }
}
