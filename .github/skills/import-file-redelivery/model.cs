#:project ../SkillHost
using Ignixa.Skills;

// Runs the TLC model. With no argument it runs every case below and compares each result with the one expected.
// With one case name it prints TLC's full output, including the counterexample.
// Exit 0: every case gave its expected result. Exit 1: some case did not. Exit 2: a tool did not run.
// name | expected | invariant | id source | marker | a live worker can lose its task | overrides
const string Cases = """
    code-crash-duplicate      violated OneResourcePerLine random    none        FALSE
    code-crash-extra-version  violated OneVersionPerLine  random    none        FALSE
    code-crash-update-lost    violated UpdateSurvives     random    none        FALSE
    code-missing              holds    NothingMissing     random    none        TRUE
    code-count                holds    CountIsLines       random    none        TRUE
    code-one-run-duplicate    holds    OneResourcePerLine random    none        FALSE MaxDeliveries=1
    code-one-run-version      holds    OneVersionPerLine  random    none        FALSE MaxDeliveries=1
    code-one-run-update       holds    UpdateSurvives     random    none        FALSE MaxDeliveries=1
    line-id-duplicate         holds    OneResourcePerLine from-line none        TRUE
    line-id-extra-version     violated OneVersionPerLine  from-line none        FALSE
    line-id-update-lost       violated UpdateSurvives     from-line none        FALSE
    late-marker-duplicate     violated OneResourcePerLine random    after-merge FALSE
    marker-duplicate          holds    OneResourcePerLine random    with-merge  TRUE
    marker-extra-version      holds    OneVersionPerLine  random    with-merge  TRUE
    marker-update-lost        holds    UpdateSurvives     random    with-merge  TRUE
    marker-missing            holds    NothingMissing     random    with-merge  TRUE
    marker-count              holds    CountIsLines       random    with-merge  TRUE
    marker-skips-uncounted    violated CountIsLines       random    with-merge  FALSE CountSkipped=FALSE
    result-before-last-batch  violated NothingMissing     random    none        FALSE WriteBeforeResult=FALSE
    reach-redelivery          violated NeverCompletesAfterRedelivery random with-merge FALSE
    reach-late-writer         violated NeverWritesAfterCompletion    random none       TRUE
    marker-no-late-write      holds    NeverWritesAfterCompletion    random with-merge TRUE
    """;

return Skill.Main(() => Tlc.Check("ImportFile", "2g", args, Tlc.Cases(Cases, columns => Tlc.Constants(
    [
        ("N", "4"), ("HasId", "{1, 3}"), ("BatchSize", "2"), ("MaxUpdates", "1"),
        ("IdSource", $"\"{columns[0]}\""), ("Marker", $"\"{columns[1]}\""), ("LiveLeaseCanExpire", columns[2]),
        ("MaxDeliveries", "3"), ("CountSkipped", "TRUE"), ("WriteBeforeResult", "TRUE"),
    ],
    columns[3..]))));
