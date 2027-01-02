#:project ../SkillHost
using System.Text.RegularExpressions;
using Ignixa.Skills;

// Replays the model's counterexample on the real server and a throwaway SQL Server. Arguments go to dotnet test.
// Exit 0: the enabled parameter finds the late write, so the defect is fixed. Exit 1: a replay failed an assertion; read
// which. Exit 2: the build, the database or the server did not run.
return Skill.Main(() => TestReplay.Run(
    Skill.Here,
    args,
    line => !Regex.IsMatch(line, @"^\s*(info|dbug|warn|fail|crit):|^\s{6}")));
