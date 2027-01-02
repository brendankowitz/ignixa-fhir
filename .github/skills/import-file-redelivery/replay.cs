#:project ../SkillHost
using Ignixa.Skills;

// Imports synthetic patients through $import on the real server and a throwaway SQL Server, then compares what is stored
// with the input file. Arguments: any of uninterrupted, crash, shutdown (default: all three).
// Exit 0: every import was correct. Exit 1: one was not; read which. Exit 2: something did not run: no answer.
return Skill.Main(() => Skill.Answer(
    ServerProgram.Run(Skill.Root, Skill.Here, "replay", "replay", args.Length > 0 ? args : ["uninterrupted", "crash", "shutdown"]),
    0,
    1));
