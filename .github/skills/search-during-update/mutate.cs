#:project ../SkillHost
using System.Text.RegularExpressions;
using Ignixa.Skills;

// Proves the replay notices a broken server, on a scratch copy of the working tree, never on the checkout.
// Runs the row-versioned searches, which must pass, then again with each mutations/*.patch (or those named) alone,
// which must fail on a missing patient. Exit 0: both held. Exit 1: one did not. Exit 2: something did not run.
const string RowVersioned = "DisplayName~rowVersioning: True&DisplayName~ReturnedOnce|DisplayName~rowVersioning: True&DisplayName~ReturnsItOnce";
const string Missing = @"^ 4\. That search returned \[\]|^ [0-9]+ searches.*: [1-9][0-9]* returned nothing";

return Skill.Main(() =>
{
    string log = Path.Combine(Skill.Here, ".scratch", "mutate.log");
    using ScratchTree tree = ScratchTree.Copy("test");
    int status = Replay(tree, log);
    if (status != 0)
    {
        return NoPass(status, log);
    }

    Console.WriteLine("PASS     unmutated");
    int survived = 0;
    foreach (string mutation in args.Length > 0 ? args.Select(Patch) : Directory.GetFiles(Path.Combine(Skill.Here, "mutations"), "*.patch").Order(StringComparer.Ordinal))
    {
        string name = Path.GetFileNameWithoutExtension(mutation);
        tree.Apply(mutation);
        status = Replay(tree, log);
        tree.Revert(mutation);
        if (status == Skill.NoAnswer)
        {
            Lines.Print(File.ReadLines(log).TakeLast(20));
            return Skill.NoAnswer;
        }

        string[] missing = [.. Lines.Matching(File.ReadAllLines(Path.Combine(tree.SkillDirectory, ".scratch", "replay.log")), Missing)];
        Console.WriteLine(missing.Length > 0 ? $"CAUGHT   {name}" : $"NOT CAUGHT ({status}) {name}");
        Lines.Print(missing.Length > 0 ? missing : File.ReadLines(log));
        survived = missing.Length > 0 ? survived : 1;
    }

    return survived;
});

static int Replay(ScratchTree tree, string log) => Skill.Logged(log, () => TestReplay.Run(
    tree.SkillDirectory,
    ["--filter", RowVersioned],
    line => Regex.IsMatch(line, @"^\s+(Passed|Failed) Ignixa|^ [0-9]\. |^ [0-9]+ (searches|overlapping pairs)|^(Total tests| +Passed:| +Failed:)")));

static int NoPass(int status, string log)
{
    if (status == Skill.NoAnswer)
    {
        Lines.Print(File.ReadLines(log).TakeLast(20));
        return Skill.NoAnswer;
    }

    Console.WriteLine("The unmutated searches failed, so the mutations would prove nothing:");
    Lines.Print(File.ReadLines(log));
    return 1;
}

static string Patch(string name) =>
    name.EndsWith(".patch", StringComparison.Ordinal) ? Path.GetFullPath(name) : Path.Combine(Skill.Here, "mutations", name + ".patch");
