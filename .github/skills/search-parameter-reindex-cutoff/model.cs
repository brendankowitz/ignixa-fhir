#:project ../SkillHost
using Ignixa.Skills;

// Runs the TLC model. With no argument it runs every case below and compares each result with the one expected.
// With one case name it prints TLC's full output, including the counterexample.
// Exit 0: every case gave its expected result. Exit 1: some case did not. Exit 2: a tool did not run.
// name | expected | invariant | bounds: writers resources acts jobs | constant overrides
const string Cases = """
    code                        violated EnabledMeansIndexed 1 1 1 1
    refuse-late-merge           holds    EnabledMeansIndexed 2 1 2 2 CompletedRefusesMerge=TRUE
    refuse-late-merge-two-rows  holds    EnabledMeansIndexed 2 2 1 2 CompletedRefusesMerge=TRUE
    no-allocation-check         violated EnabledMeansIndexed 2 1 2 2 CompletedRefusesMerge=TRUE AllocationChecksBarrier=FALSE
    cutoff-before-barrier       violated EnabledMeansIndexed 2 1 2 2 CompletedRefusesMerge=TRUE BarrierBeforeCutoff=FALSE
    no-drain                    violated EnabledMeansIndexed 2 1 2 2 CompletedRefusesMerge=TRUE DrainBeforeScan=FALSE
    unfenced-index-write        violated EnabledMeansIndexed 2 1 2 2 CompletedRefusesMerge=TRUE FencedIndexWrite=FALSE
    failed-range-ignored        violated EnabledMeansIndexed 2 1 2 2 CompletedRefusesMerge=TRUE FailedRangeBlocksEnable=FALSE
    finish-ignores-owner        violated EnabledMeansIndexed 2 1 2 2 CompletedRefusesMerge=TRUE FinishChecksOwner=FALSE
    reach-reindexed-stale-write violated NeverEnablesAfterDrainedStaleWrite 2 1 2 2 CompletedRefusesMerge=TRUE
    reach-second-activation     violated NeverEnablesSecondActivation 2 1 2 2 CompletedRefusesMerge=TRUE
    reach-refused-allocation    violated NeverRefusesStaleAllocation 2 1 2 2 CompletedRefusesMerge=TRUE
    """;

return Skill.Main(() => Tlc.Check("ReindexCutoff", "4g", args, Tlc.Cases(Cases, columns => Tlc.Constants(
    [
        ("Writers", Set("w", columns[0])), ("Resources", Set("r", columns[1])), ("MaxAct", columns[2]), ("MaxJobs", columns[3]),
        ("CompletedRefusesMerge", "FALSE"), ("AllocationChecksBarrier", "TRUE"), ("BarrierBeforeCutoff", "TRUE"),
        ("DrainBeforeScan", "TRUE"), ("FencedIndexWrite", "TRUE"), ("FailedRangeBlocksEnable", "TRUE"), ("FinishChecksOwner", "TRUE"),
    ],
    columns[4..]))));

// Writers = {w1,w2} for 2.
static string Set(string prefix, string count) =>
    $"{{{string.Join(',', Enumerable.Range(1, int.Parse(count)).Select(i => prefix + i))}}}";
