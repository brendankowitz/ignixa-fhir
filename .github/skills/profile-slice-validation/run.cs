#:project ../SkillHost
using Ignixa.Skills;

// Validates every telecom array in the bound against every sliced Patient profile in the bound with the production
// validator at Full depth, and compares the broken slicing rules with those of the R4 specification.
// Exit 0: no violation. Exit 1: exactly the violations in known-findings.txt. Exit 3: a new or changed violation.
// Exit 2: something did not run: no answer.
// Argument: the most items in an array, 2 or 3 (default 3).
return Skill.Main(() => args is [] or ["2"] or ["3"]
    ? DotNet.Run(
        Path.Combine(Skill.Here, "verifier"), [Path.Combine(Skill.Here, "known-findings.txt"), args is [var size] ? size : "3"], 0, 1, 3)
    : throw new NoAnswerException("The argument is 2 or 3."));
