#:project ../SkillHost
using Ignixa.Skills;

// Runs the TLC model. With no argument it runs every case below and compares each result with the one expected.
// With one case name it prints TLC's full output, including the counterexample.
// Exit 0: every case gave its expected result. Exit 1: some case did not. Exit 2: a tool did not run.
// name | expected | invariant | output mode | a live worker can lose its task | overrides
const string Cases = """
    code-crash-repeated       violated NothingRepeated append   FALSE
    code-pause-repeated       violated NothingRepeated append   TRUE
    code-missing              holds    NothingMissing  append   TRUE
    truncate-crash-repeated   holds    NothingRepeated truncate FALSE
    truncate-crash-missing    holds    NothingMissing  truncate FALSE
    truncate-pause-repeated   violated NothingRepeated truncate TRUE
    truncate-pause-missing    violated NothingMissing  truncate TRUE
    own-file-repeated         holds    NothingRepeated own-file TRUE
    own-file-missing          holds    NothingMissing  own-file TRUE
    no-wait                   violated NothingMissing  append   TRUE  WaitForAllWorkers=FALSE
    result-before-last-append violated NothingMissing  append   TRUE  AppendBeforeResult=FALSE
    reach-redelivery          violated NeverCompletesAfterRedelivery own-file TRUE
    reach-late-writer         violated NeverWritesAfterCompletion    append TRUE
    crash-no-late-append      holds    NeverWritesAfterCompletion    append FALSE
    """;

return Skill.Main(() => Tlc.Check("ExportOutput", "2g", args, Tlc.Cases(Cases, columns => Tlc.Constants(
    [
        ("Partitions", "{p1, p2}"), ("Chunks", "2"), ("MaxDeliveries", "3"),
        ("Output", $"\"{columns[0]}\""), ("LiveLeaseCanExpire", columns[1]),
        ("WaitForAllWorkers", "TRUE"), ("AppendBeforeResult", "TRUE"),
    ],
    columns[2..]))));
