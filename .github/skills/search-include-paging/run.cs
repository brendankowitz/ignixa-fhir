#:project ../SkillHost
using Ignixa.Skills;

// Pages through every bounded query on every bounded graph on a SQL Server: the one IGNIXA_PAGING_SQL names, or a
// throwaway one. Arguments go to the verifier (--first stops at the first violating graph).
// Exit 0: pass. Exit 1: property violated. Exit 2: did not run.
return Skill.Main(() =>
{
    string program = DotNet.Build(Path.Combine(Skill.Here, "verifier"));
    return SqlContainer.Provide(
        "IGNIXA_PAGING_SQL",
        ";Connect Timeout=5",
        utf8Collation: false,
        attempts: 1,
        environment => Skill.Answer(DotNet.Exec(program, [Skill.Root, .. args], environment), 0, 1));
});
