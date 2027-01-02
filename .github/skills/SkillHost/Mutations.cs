using System.Text.RegularExpressions;

namespace Ignixa.Skills;

/// <summary>
/// Shows that a check can fail and can pass: applies each patch alone to a <see cref="ScratchTree"/>, runs the check there
/// into .scratch/mutate.log, and compares its exit code and output with the mutation's.
/// </summary>
public static class Mutations
{
    /// <param name="names">The mutations to run, or none for all of them.</param>
    /// <param name="check">Runs the check in the copy with the mutation's arguments, and returns its exit code.</param>
    /// <param name="paths">Paths the copy needs besides those <see cref="ScratchTree.Copy"/> always takes.</param>
    /// <returns>0 if every mutation did as expected, 1 if one did not, 2 if the check gave no answer.</returns>
    public static int Check(
        IReadOnlyList<Mutation> mutations,
        IReadOnlyList<string> names,
        MutationReport report,
        Func<ScratchTree, IReadOnlyList<string>, int> check,
        params string[] paths)
    {
        Mutation[] selected = names.Count == 0
            ? [.. mutations]
            : [.. names.Select(name => mutations.FirstOrDefault(m => m.Name == name) ?? throw new NoAnswerException($"Unknown patch {name}."))];
        string log = Path.Combine(Skill.Here, ".scratch", "mutate.log");
        using ScratchTree tree = ScratchTree.Copy(paths);
        bool unexpected = false;
        foreach (Mutation mutation in selected)
        {
            string patch = Path.Combine(Skill.Here, mutation.Folder, mutation.Name + ".patch");
            tree.Apply(patch);
            int status = Skill.Logged(log, () => check(tree, mutation.Arguments));
            tree.Revert(patch);
            string[] lines = File.ReadAllLines(log);
            if (status == Skill.NoAnswer)
            {
                Lines.Print(lines.TakeLast(20));
                return Skill.NoAnswer;
            }

            bool expected = status == mutation.Expected && lines.Any(new Regex(mutation.Pattern).IsMatch);
            unexpected |= !expected;
            Console.WriteLine($"{(expected ? "AS EXPECTED" : "UNEXPECTED"),-12} {mutation.Name} (exit {status})");
            if (report.After is int after)
            {
                Lines.Print(Lines.Matching(lines, mutation.Pattern, after, report.FirstMatchOnly ? 1 : int.MaxValue));
            }

            if (report.Summary is not null)
            {
                Lines.Print(Lines.Matching(lines, report.Summary));
            }
        }

        return unexpected ? 1 : 0;
    }
}
