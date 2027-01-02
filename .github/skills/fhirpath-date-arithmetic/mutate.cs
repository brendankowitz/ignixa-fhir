#:project ../SkillHost
using Ignixa.Skills;

// Shows that run.cs can fail and can pass, on a scratch copy of the working tree, never on the checkout.
// Each file in mutations/ breaks product code that is right today, so run.cs must report the new violation named here.
// diagnostics/resolve-all-findings removes the causes of all known findings, so run.cs must pass.
// Arguments: some of those names. Exit 0: all as expected. Exit 1: one was not. Exit 2: something did not run.
Mutation[] mutations =
[
    // A wrong answer on a value that is right today, in the part of the bound the patch breaks.
    new("year-is-360-days", 3, @"^NEW +calendar Date\(Year\)"),
    new("keep-fraction-of-hour", 3, @"^NEW +calendar DateTime\(Minute\)"),
    new("week-is-five-days", 3, @"^NEW +calendar Date\(Day\)"),
    new("month-is-30-days", 3, @"^NEW +calendar Date\(Month\)"),
    new("drop-fraction-of-second", 3, @"^NEW +fraction DateTime\(Millisecond\)"),
    new("ignore-unsupported-unit", 3, @"^NEW +calendar Date\(Day\)"),
    new("resolve-all-findings", 0, "^PASS$") { Folder = "diagnostics" },
];

return Skill.Main(() => Mutations.Check(
    mutations,
    args,
    new MutationReport(After: 1, Summary: "^FAIL"),
    (tree, _) => DotNet.Run(
        Path.Combine(tree.SkillDirectory, "verifier"), [Path.Combine(tree.SkillDirectory, "known-findings.txt")], 0, 1, 3)));
