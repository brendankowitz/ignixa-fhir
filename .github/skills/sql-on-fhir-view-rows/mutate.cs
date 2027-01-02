#:project ../SkillHost
using Ignixa.Skills;

// Shows that run.cs can fail and can pass, on a scratch copy of the working tree, never on the checkout.
// Each file in mutations/ breaks product code that is right today, so run.cs 3 must report a new violation.
// diagnostics/resolve-all-findings removes the causes of all known findings, so run.cs must pass.
// Arguments: some of those names. Exit 0: all as expected. Exit 1: one was not. Exit 2: something did not run.
const string NewViolation = "^NEW +(single|batch) ";
Mutation[] mutations =
[
    new("for-each-or-null-drops-empty", 3, NewViolation) { Arguments = ["3"] },
    new("union-removes-duplicates", 3, NewViolation) { Arguments = ["3"] },
    new("empty-nested-select-keeps-parent", 3, NewViolation) { Arguments = ["3"] },
    new("batch-union-replaces-first-select", 3, NewViolation) { Arguments = ["3"] },
    new("union-uses-outer-row-index", 3, NewViolation) { Arguments = ["3"] },
    // The whole bound must pass, not only the small one.
    new("resolve-all-findings", 0, "^PASS$") { Folder = "diagnostics", Arguments = ["4"] },
];

return Skill.Main(() => Mutations.Check(
    mutations,
    args,
    new MutationReport(After: 4, Summary: "^FAIL"),
    (tree, size) => DotNet.Run(
        Path.Combine(tree.SkillDirectory, "verifier"), [Path.Combine(tree.SkillDirectory, "known-findings.txt"), .. size], 0, 1, 3)));
