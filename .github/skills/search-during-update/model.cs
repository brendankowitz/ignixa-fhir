#:project ../SkillHost
using Ignixa.Skills;

// Runs the TLC model. With no argument it runs every case below and compares each result with the one expected.
// With one case name it prints TLC's full output, including the counterexample.
// Exit 0: every case gave its expected result. Exit 1: some case did not. Exit 2: a tool did not run.
// name | expected | invariant | criteria | constant overrides
const string Cases = """
    code                    violated NeverOmitted    "Token","String"
    one-criterion           holds    NeverOmitted    "Token"
    row-versions            holds    NeverOmitted    "Token","String" RowVersions=TRUE
    row-versions-twice      holds    NeverTwice      "Token","String" RowVersions=TRUE
    one-criterion-twice     violated NeverTwice      "Token"
    split-merge             violated NeverOmitted    "Token","String" RowVersions=TRUE MergeIsAtomic=FALSE
    fetch-current-only      violated NeverOmitted    "Token","String" RowVersions=TRUE FetchIgnoresHistory=FALSE
    fetch-current-only-lock violated NeverOmitted    "Token"          FetchIgnoresHistory=FALSE
    reach-new-version       violated ReachNewVersion "Token"
    """;

return Skill.Main(() => Tlc.Check("SearchDuringUpdate", "1g", args, Tlc.Cases(Cases, columns => Tlc.Constants(
    [
        ("Criteria", $"{{{columns[0]}}}"), ("MaxUpdates", "3"),
        ("RowVersions", "FALSE"), ("MergeIsAtomic", "TRUE"), ("FetchIgnoresHistory", "TRUE"),
    ],
    columns[1..]))));
