#:project ../SkillHost
using Ignixa.Skills;

// Checks the oracle, not the product: compares its valid or invalid with Firely's validator on the differential profiles.
// Exit 0: all agree. Exit 1: some differ. Exit 2: something did not run.
// Argument: the most items in an array, 1 to 3 (default 2).
return Skill.Main(() => args is [] or ["1"] or ["2"] or ["3"]
    ? DotNet.Run(Path.Combine(Skill.Here, "reference"), [args is [var size] ? size : "2"], 0, 1)
    : throw new NoAnswerException("The argument is 1, 2 or 3."));
