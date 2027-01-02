#:project ../SkillHost
using Ignixa.Skills;

// Posts every transaction in the bound to the real server on a throwaway SQL Server, and checks what it stored.
// Exit 0: no violation. Exit 1: only the violations in known-findings.txt. Exit 3: a new violation.
// Exit 2: something did not run: no answer.
return Skill.Main(() =>
{
    Skill.NoArguments(args);
    return Skill.Answer(ServerProgram.Run(Skill.Root, Skill.Here, "verifier", "run", [Path.Combine(Skill.Here, "known-findings.txt")]), 0, 1, 3);
});
