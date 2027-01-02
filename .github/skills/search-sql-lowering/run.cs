#:project ../SkillHost
using Ignixa.Skills;

// Runs every bounded query over every bounded graph on a SQL Server: the one IGNIXA_LOWERING_SQL names, or a
// throwaway one. Exit 0: pass. Exit 1: property violated. Exit 2: did not run.
return Skill.Main(() =>
{
    Skill.NoArguments(args);
    string program = DotNet.Build(Path.Combine(Skill.Here, "verifier"));
    return SqlContainer.Provide(
        "IGNIXA_LOWERING_SQL",
        ";Connect Timeout=5",
        utf8Collation: false,
        attempts: 1,
        environment => Skill.Answer(DotNet.Exec(program, [Skill.Root], environment), 0, 1));
});
