#:project ../SkillHost
using System.Text.RegularExpressions;
using Ignixa.Skills;

// Proves the check can pass and can fail, on a scratch copy of the working tree, never on the checkout.
// 1. Applies diagnostics/*.patch, which remove the known findings, and expects a full pass.
// 2. On top of those, applies each mutations/*.patch (or those named) alone, and expects a violation.
// Exit 0 only if both hold. Exit 2: a run gave no answer, so neither was shown.
return Skill.Main(() =>
{
    string log = Path.Combine(Skill.Here, ".scratch", "mutate.log");
    using ScratchTree tree = ScratchTree.Copy();
    foreach (string diagnostic in Patches("diagnostics"))
    {
        int status = Skill.Logged(log, () => Check(tree, "--first"));
        if (status == Skill.NoAnswer)
        {
            return NoAnswer(log);
        }

        IEnumerable<string> kinds = File.ReadLines(log).Where(line => Regex.IsMatch(line, "^  [A-Z].*violations")).Select(line => line.Split(':')[0]);
        Console.WriteLine($"exit {status} before {Path.GetFileNameWithoutExtension(diagnostic)}: {string.Join(';', kinds)}");
        tree.Apply(diagnostic);
    }

    int full = Skill.Logged(log, () => Check(tree));
    if (full == Skill.NoAnswer)
    {
        return NoAnswer(log);
    }

    if (full != 0)
    {
        Console.WriteLine("NO PASS with the diagnostics applied, so the mutations would prove nothing:");
        Lines.Print(File.ReadLines(log).TakeLast(40));
        return 1;
    }

    Lines.Print(Lines.Matching(File.ReadAllLines(log), "^(PASS|[0-9]+ searches)"));
    int survived = 0;
    foreach (string mutation in args.Length > 0 ? args.Select(Patch) : Patches("mutations"))
    {
        string name = Path.GetFileNameWithoutExtension(mutation);
        tree.Apply(mutation);
        int status = Skill.Logged(log, () => Check(tree, "--first"));
        tree.Revert(mutation);
        if (status == Skill.NoAnswer)
        {
            return NoAnswer(log);
        }

        string[] lines = File.ReadAllLines(log);
        if (status == 1)
        {
            Console.WriteLine($"CAUGHT   {name}");
            Lines.Print(lines.SkipWhile(line => !line.StartsWith("FAIL", StringComparison.Ordinal)).Take(9));
        }
        else
        {
            Console.WriteLine($"NOT CAUGHT ({status}) {name}");
            Lines.Print(lines.TakeLast(8));
            survived = 1;
        }
    }

    return survived;
});

static int Check(ScratchTree tree, params string[] arguments)
{
    string program = DotNet.Build(Path.Combine(tree.SkillDirectory, "verifier"));
    return SqlContainer.Provide(
        "IGNIXA_PAGING_SQL",
        ";Connect Timeout=5",
        utf8Collation: false,
        attempts: 1,
        environment => Skill.Answer(DotNet.Exec(program, [tree.Root, .. arguments], environment), 0, 1));
}

static int NoAnswer(string log)
{
    Lines.Print(File.ReadLines(log).TakeLast(20));
    return Skill.NoAnswer;
}

static IEnumerable<string> Patches(string folder) =>
    Directory.GetFiles(Path.Combine(Skill.Here, folder), "*.patch").Order(StringComparer.Ordinal);

static string Patch(string name) =>
    name.EndsWith(".patch", StringComparison.Ordinal) ? Path.GetFullPath(name) : Path.Combine(Skill.Here, "mutations", name + ".patch");
