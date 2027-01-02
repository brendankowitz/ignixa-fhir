#:project ../SkillHost
using Ignixa.Skills;

// Shows that replay.cs can fail and can pass, on a scratch copy of the working tree, never on the checkout.
// break-drop-last-line-of-batch must lose lines in an uninterrupted import; fix-id-from-line must remove the duplicate
// patients after a crash but not the overwrites; fix-skip-written-lines must make the crash correct.
// Arguments: some of those names. Exit 0: all as expected. Exit 1: one was not. Exit 2: something did not run.
Mutation[] mutations =
[
    new("break-drop-last-line-of-batch", 1, "^WRONG .*missing [1-9]") { Arguments = ["uninterrupted"] },
    new("fix-id-from-line", 1, "^WRONG .*missing 0, .*twice or more 0, .*extra version [1-9].*LOST") { Arguments = ["crash"] },
    new("fix-skip-written-lines", 0, "^CORRECT crash") { Arguments = ["uninterrupted", "crash"] },
];

return Skill.Main(() => Mutations.Check(
    mutations,
    args,
    new MutationReport(After: null, Summary: "^(CORRECT|WRONG)"),
    (tree, scenarios) => Skill.Answer(ServerProgram.Run(tree.Root, tree.SkillDirectory, "replay", "replay", scenarios), 0, 1)));
