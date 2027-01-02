#:project ../SkillHost
using Ignixa.Skills;

// Shows that run.cs can fail and can pass, on a scratch copy of the working tree, never on the checkout.
// Each file in mutations/ breaks product code that is right today, so run.cs must report a new violation.
// diagnostics/resolve-all-findings removes the causes of all known findings, so run.cs must pass.
// Arguments: some of those names. Exit 0: all as expected. Exit 1: one was not. Exit 2: something did not run.
const string NewViolation = "^NEW +new ";
Mutation[] mutations =
[
    new("closed-allows-other-items", 3, NewViolation) { Arguments = ["2"] },
    new("open-at-end-allows-items-anywhere", 3, NewViolation) { Arguments = ["2"] },
    new("max-allows-one-more", 3, NewViolation) { Arguments = ["2"] },
    new("min-ignored-when-empty", 3, NewViolation) { Arguments = ["2"] },
    new("any-discriminator-is-enough", 3, NewViolation) { Arguments = ["2"] },
    new("ordered-not-read", 3, NewViolation) { Arguments = ["2"] },
    // Needs an item between two others.
    new("other-item-resets-order", 3, NewViolation) { Arguments = ["3"] },
    new("resolve-all-findings", 0, "^PASS$") { Folder = "diagnostics", Arguments = ["3"] },
];

return Skill.Main(() => Mutations.Check(
    mutations,
    args,
    new MutationReport(After: 4, Summary: "^(BOUND|FAIL)"),
    (tree, size) => DotNet.Run(
        Path.Combine(tree.SkillDirectory, "verifier"), [Path.Combine(tree.SkillDirectory, "known-findings.txt"), .. size], 0, 1, 3)));
