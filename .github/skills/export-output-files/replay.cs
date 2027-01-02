#:project ../SkillHost
using Ignixa.Skills;

// Exports 600 synthetic patients from the real server on a throwaway SQL Server, and compares the manifest with the
// files. Arguments: any of uninterrupted, crash, pause (default: all three).
// Exit 0: every export was correct. Exit 1: one was not; read which. Exit 2: something did not run: no answer.
return Skill.Main(() => Skill.Answer(
    ServerProgram.Run(Skill.Root, Skill.Here, "replay", "replay", args.Length > 0 ? args : ["uninterrupted", "crash", "pause"]),
    0,
    1));
