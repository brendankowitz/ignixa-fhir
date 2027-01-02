#:project ../SkillHost
using Ignixa.Skills;

// Shows that run.cs can fail and can pass, on a scratch copy of the working tree, never on the checkout.
// Each file in mutations/ breaks product code that works today, so run.cs must report the new violation named here.
// diagnostics/resolve-every-fullurl resolves every link in the bound, so run.cs must pass.
// Arguments: some of those names. Exit 0: all as expected. Exit 1: one was not. Exit 2: something did not run.
Mutation[] mutations =
[
    new("keep-planned-id", 3, "^NEW +uuid subject WrongTarget"),
    new("keep-old-index", 3, "^NEW +uuid subject NotIndexed"),
    new("resolve-earlier-entries-only", 3, "^NEW +uuid cycle Unresolved"),
    new("resolve-every-fullurl", 0, "^PASS$") { Folder = "diagnostics" },
];

return Skill.Main(() => Mutations.Check(
    mutations,
    args,
    new MutationReport(After: null, Summary: "^(NEW|PASS|FAIL|[0-9]+ transactions)"),
    (tree, _) => Skill.Answer(
        ServerProgram.Run(
            tree.Root, tree.SkillDirectory, "verifier", "run", [Path.Combine(tree.SkillDirectory, "known-findings.txt")]),
        0,
        1,
        3)));
