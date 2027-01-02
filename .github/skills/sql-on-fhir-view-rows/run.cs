#:project ../SkillHost
using Ignixa.Skills;

// Evaluates every view in the bound on every resource in the bound with the production SqlOnFhirEvaluator, and compares
// the rows with the specification's.
// Exit 0: no violation. Exit 1: exactly the violations in known-findings.txt. Exit 3: a new or changed violation.
// Exit 2: something did not run: no answer.
// Argument: the most selection structures in a view, 3 or 4 (default 4).
return Skill.Main(() => args is [] or ["3"] or ["4"]
    ? DotNet.Run(
        Path.Combine(Skill.Here, "verifier"), [Path.Combine(Skill.Here, "known-findings.txt"), args is [var size] ? size : "4"], 0, 1, 3)
    : throw new NoAnswerException("The argument is 3 or 4."));
