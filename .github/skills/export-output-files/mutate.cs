#:project ../SkillHost
using Ignixa.Skills;

// Shows that replay.cs can fail and can pass, on a scratch copy of the working tree, never on the checkout.
// break-publish-after-one-partition must lose patients in an uninterrupted export; fix-file-per-delivery must make the
// crash and the pause correct; fix-replace-file must make the crash correct. Arguments: some of those names.
// Exit 0: all as expected. Exit 1: one was not. Exit 2: something did not run.
Mutation[] mutations =
[
    new("break-publish-after-one-partition", 1, "^WRONG .*missing [1-9]") { Arguments = ["uninterrupted"] },
    new("fix-file-per-delivery", 0, "^CORRECT pause, after") { Arguments = ["uninterrupted", "crash", "pause"] },
    new("fix-replace-file", 0, "^CORRECT crash") { Arguments = ["crash"] },
];

return Skill.Main(() => Mutations.Check(
    mutations,
    args,
    new MutationReport(After: null, Summary: "^(CORRECT|WRONG)"),
    (tree, scenarios) => Skill.Answer(ServerProgram.Run(tree.Root, tree.SkillDirectory, "replay", "replay", scenarios), 0, 1)));
