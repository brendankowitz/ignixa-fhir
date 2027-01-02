#:project ../SkillHost
using System.Text.RegularExpressions;
using Ignixa.Skills;

// Runs the unmodified server against a throwaway SQL Server, with searches that overlap an update. Arguments go to
// dotnet test. Exit 0: every search returned each patient once. Exit 1: a replay failed an assertion; read which
// (SKILL.md lists the expected ones). Exit 2: the build, the database or the server did not run.
return Skill.Main(() => TestReplay.Run(
    Skill.Here,
    args,
    line => Regex.IsMatch(line, @"^\s+(Passed|Failed) Ignixa|^ [0-9]\. |^ [0-9]+ (searches|overlapping pairs)|^(Total tests| +Passed:| +Failed:)")));
