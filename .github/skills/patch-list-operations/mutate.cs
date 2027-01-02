#:project ../SkillHost
using Ignixa.Skills;

// Shows that run.cs can fail and can pass, on a scratch copy of the working tree, never on the checkout.
// Each file in mutations/ breaks product code that is right today, so run.cs must report the new violation named here.
// diagnostics/resolve-all-findings removes the causes of all known findings, so run.cs must pass.
// Arguments: some of those names. Exit 0: all as expected. Exit 1: one was not. Exit 2: something did not run.
Mutation[] mutations =
[
    new("insert-one-late", 3, @"NEW .*telecom \| Insert: saved another list"),
    new("insert-past-end-appends", 3, @"NEW .*telecom \| Insert: saved a patch that must be refused"),
    new("delete-last-element", 3, @"NEW .*telecom \| Delete: saved another list"),
    new("replace-keeps-old", 3, @"NEW .*telecom \| Replace: saved another list"),
    // Right for one operation, wrong for a sequence.
    new("reverse-operations", 3, @"NEW .*telecom \| .*\]: [^>]*; "),
    new("keep-cached-views", 3, @"NEW .*telecom \| .*\]: [^>]*; "),
    new("resolve-all-findings", 0, "^PASS") { Folder = "diagnostics" },
];

return Skill.Main(() => Mutations.Check(
    mutations,
    args,
    new MutationReport(After: 0, Summary: null, FirstMatchOnly: true),
    (tree, _) => DotNet.Run(
        Path.Combine(tree.SkillDirectory, "verifier"), [Path.Combine(tree.SkillDirectory, "known-findings.txt")], 0, 1, 3)));
