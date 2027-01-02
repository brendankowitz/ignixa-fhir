#:project ../SkillHost
using Ignixa.Skills;

// Evaluates every date/time sum in the bound with the production FHIRPath parser and interpreter, and compares each
// answer with the specification's.
// Exit 0: no violation. Exit 1: exactly the violations in known-findings.txt. Exit 3: a new or changed violation.
// Exit 2: something did not run: no answer.
return Skill.Main(() =>
{
    Skill.NoArguments(args);
    return DotNet.Run(Path.Combine(Skill.Here, "verifier"), [Path.Combine(Skill.Here, "known-findings.txt")], 0, 1, 3);
});
