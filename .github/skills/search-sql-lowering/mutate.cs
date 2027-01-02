#:project ../SkillHost
using Ignixa.Skills;

// Proves the check can fail. Applies each mutations/*.patch (or those named) to a scratch copy of the working tree,
// never to the checkout, and runs run.cs there. Exit 0 only if every mutation makes the check report a violation.
// Exit 2: a run gave no answer.
return Skill.Main(() =>
{
    using ScratchTree tree = ScratchTree.Copy();
    int survived = 0;
    IEnumerable<string> mutations = args.Length > 0
        ? args.Select(Patch)
        : Directory.GetFiles(Path.Combine(Skill.Here, "mutations"), "*.patch").Order(StringComparer.Ordinal);
    foreach (string mutation in mutations)
    {
        string name = Path.GetFileNameWithoutExtension(mutation);
        string log = Path.Combine(Skill.Here, ".scratch", name + ".log");
        tree.Apply(mutation);
        int status = Skill.Logged(log, () => Check(tree));
        tree.Revert(mutation);
        string[] lines = File.ReadAllLines(log);
        if (status == Skill.NoAnswer)
        {
            Lines.Print(lines.TakeLast(20));
            return Skill.NoAnswer;
        }

        if (status == 1)
        {
            Console.WriteLine($"CAUGHT   {name}");
            Lines.Print(Violations(lines).Take(12));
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

static int Check(ScratchTree tree)
{
    string program = DotNet.Build(Path.Combine(tree.SkillDirectory, "verifier"));
    return SqlContainer.Provide(
        "IGNIXA_LOWERING_SQL",
        ";Connect Timeout=5",
        utf8Collation: false,
        attempts: 1,
        environment => Skill.Answer(DotNet.Exec(program, [tree.Root], environment), 0, 1));
}

// Each run of lines from one starting with FAIL to the next one containing "must return".
static IEnumerable<string> Violations(IEnumerable<string> lines)
{
    bool inside = false;
    foreach (string line in lines)
    {
        inside |= line.StartsWith("FAIL", StringComparison.Ordinal);
        if (inside)
        {
            yield return line;
            inside = !line.Contains("must return", StringComparison.Ordinal);
        }
    }
}

static string Patch(string name) =>
    name.EndsWith(".patch", StringComparison.Ordinal) ? Path.GetFullPath(name) : Path.Combine(Skill.Here, "mutations", name + ".patch");
