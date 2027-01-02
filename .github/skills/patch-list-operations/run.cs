#:project ../SkillHost
using Ignixa.Skills;

// Exit codes: 0 nothing found, 1 exactly the known findings, 2 did not run, 3 something new or changed.
// Options: --probe prints single operations and what the server saves; --accept rewrites known-findings.txt.
return Skill.Main(() => DotNet.Run(
    Path.Combine(Skill.Here, "verifier"),
    args switch
    {
        ["--probe"] => ["--probe"],
        [] or ["--accept"] => [Path.Combine(Skill.Here, "known-findings.txt"), .. args],
        _ => throw new NoAnswerException("The argument is --probe or --accept, or none."),
    },
    0,
    1,
    3));
