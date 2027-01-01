#!/usr/bin/env bash
# Runs the TLC model. With no argument it runs every case below and compares each result with the one expected.
# With one case name it prints TLC's full output, including the counterexample.
# Exit 0: every case gave its expected result. Exit 1: some case did not. Exit 2: a tool did not run.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
work="$here/.scratch"
jar="$work/tla2tools.jar"
# TLC 1.7.4 on eclipse-temurin:21-jre.
jar_url="https://github.com/tlaplus/tlaplus/releases/download/v1.7.4/tla2tools.jar"
jar_sha="936a262061c914694dfd669a543be24573c45d5aa0ff20a8b96b23d01e050e88"
java_image="eclipse-temurin@sha256:6685f53f44eb3e4878625c6995e05384066e9d400df2eb18fcc7888740492ec7"

# name | expected | invariant | bounds: writers resources acts jobs | constant overrides
cases='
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
'

mkdir -p "$work"
[ -f "$jar" ] || curl -fsSL -o "$jar" "$jar_url" || exit 2
echo "$jar_sha  $jar" | sha256sum --check --quiet || exit 2

check() { # name invariant writers resources acts jobs overrides...
    local name="$1" invariant="$2" writers="$3" resources="$4" acts="$5" jobs="$6" override
    shift 6
    local dir="$work/$name"
    rm -rf "$dir" && mkdir -p "$dir" && cp "$here/model/ReindexCutoff.tla" "$dir/"
    declare -A flag=([CompletedRefusesMerge]=FALSE [AllocationChecksBarrier]=TRUE [BarrierBeforeCutoff]=TRUE
        [DrainBeforeScan]=TRUE [FencedIndexWrite]=TRUE [FailedRangeBlocksEnable]=TRUE [FinishChecksOwner]=TRUE)
    for override in "$@"; do flag["${override%%=*}"]="${override#*=}"; done
    {
        echo "SPECIFICATION Spec"
        echo "INVARIANT $invariant"
        echo "CHECK_DEADLOCK FALSE"
        echo "CONSTANTS"
        echo "  Writers = {$(seq -s, -f 'w%g' "$writers")}"
        echo "  Resources = {$(seq -s, -f 'r%g' "$resources")}"
        echo "  MaxAct = $acts"
        echo "  MaxJobs = $jobs"
        for override in "${!flag[@]}"; do echo "  $override = ${flag[$override]}"; done
    } > "$dir/ReindexCutoff.cfg"
    docker run --rm --network none --user "$(id -u):$(id -g)" -v "$work:/work" -w "/work/$name" "$java_image" \
        java -Xmx4g -XX:+UseParallelGC -Djava.io.tmpdir="/work/$name" -cp /work/tla2tools.jar tlc2.TLC -workers auto \
        -metadir "/work/$name/states" ReindexCutoff > "$dir/out.log" 2>&1 || true
    rm -rf "$dir/states"
    if grep -q "Invariant $invariant is violated" "$dir/out.log"; then result=violated
    elif grep -q "Model checking completed. No error has been found." "$dir/out.log"; then result=holds
    else result=broken; fi
}

failed=0 found=0
while read -r name expected invariant writers resources acts jobs overrides; do
    [ -n "$name" ] || continue
    [ $# -eq 0 ] || [ "$1" = "$name" ] || continue
    found=1
    # shellcheck disable=SC2086
    check "$name" "$invariant" "$writers" "$resources" "$acts" "$jobs" $overrides </dev/null
    [ $# -eq 0 ] || cat "$work/$name/out.log"
    states="$(grep -Eo '[0-9,]+ distinct states found' "$work/$name/out.log" | tail -n 1 || true)"
    verdict=ok
    [ "$result" = "$expected" ] || { verdict=UNEXPECTED; failed=1; }
    [ "$result" != broken ] || { tail -n 20 "$work/$name/out.log"; exit 2; }
    printf '%-10s %-28s %-9s %s\n' "$verdict" "$name" "$result" "$states"
done <<< "$cases"
[ "$found" -eq 1 ] || { echo "No case named '$1'." >&2; exit 2; }
exit "$failed"
