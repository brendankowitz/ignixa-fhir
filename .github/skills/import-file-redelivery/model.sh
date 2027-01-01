#!/usr/bin/env bash
# Runs the TLC model. With no argument it runs every case below and compares each result with the one expected.
# With one case name it prints TLC's full output, including the counterexample.
# Exit 0: every case gave its expected result. Exit 1: some case did not. Exit 2: a tool did not run.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
work="$here/.scratch/model"
jar="$work/tla2tools.jar"
# TLC 1.7.4 on eclipse-temurin:21-jre.
jar_url="https://github.com/tlaplus/tlaplus/releases/download/v1.7.4/tla2tools.jar"
jar_sha="936a262061c914694dfd669a543be24573c45d5aa0ff20a8b96b23d01e050e88"
java_image="eclipse-temurin@sha256:6685f53f44eb3e4878625c6995e05384066e9d400df2eb18fcc7888740492ec7"

# name | expected | invariant | id source | marker | a live worker can lose its task | overrides
cases='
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
reach-late-writer         violated NeverWritesAfterCompletion    random with-merge TRUE
'

mkdir -p "$work"
[ -f "$jar" ] || curl -fsSL -o "$jar" "$jar_url" || exit 2
echo "$jar_sha  $jar" | sha256sum --check --quiet || exit 2

check() { # name invariant id-source marker live-expiry overrides...
    local name="$1" invariant="$2" ids="$3" marker="$4" live="$5" override
    shift 5
    local dir="$work/$name"
    rm -rf "$dir" && mkdir -p "$dir" && cp "$here/model/ImportFile.tla" "$dir/"
    declare -A flag=([MaxDeliveries]=3 [CountSkipped]=TRUE [WriteBeforeResult]=TRUE)
    for override in "$@"; do flag["${override%%=*}"]="${override#*=}"; done
    {
        echo "SPECIFICATION Spec"
        echo "INVARIANT $invariant"
        echo "CHECK_DEADLOCK FALSE"
        echo "CONSTANTS"
        echo "  N = 4"
        echo "  HasId = {1, 3}"
        echo "  BatchSize = 2"
        echo "  MaxUpdates = 1"
        echo "  IdSource = \"$ids\""
        echo "  Marker = \"$marker\""
        echo "  LiveLeaseCanExpire = $live"
        for override in "${!flag[@]}"; do echo "  $override = ${flag[$override]}"; done
    } > "$dir/ImportFile.cfg"
    docker run --rm --network none --user "$(id -u):$(id -g)" -v "$work:/work" -w "/work/$name" "$java_image" \
        java -Xmx2g -XX:+UseParallelGC -Djava.io.tmpdir="/work/$name" -cp /work/tla2tools.jar tlc2.TLC -workers auto \
        -metadir "/work/$name/states" ImportFile > "$dir/out.log" 2>&1 || true
    rm -rf "$dir/states"
    if grep -q "Invariant $invariant is violated" "$dir/out.log"; then result=violated
    elif grep -q "Model checking completed. No error has been found." "$dir/out.log"; then result=holds
    else result=broken; fi
}

failed=0 found=0
while read -r name expected invariant ids marker live overrides; do
    [ -n "$name" ] || continue
    [ $# -eq 0 ] || [ "$1" = "$name" ] || continue
    found=1
    # shellcheck disable=SC2086
    check "$name" "$invariant" "$ids" "$marker" "$live" $overrides </dev/null
    [ $# -eq 0 ] || cat "$work/$name/out.log"
    states="$(grep -Eo '[0-9,]+ distinct states found' "$work/$name/out.log" | tail -n 1 || true)"
    verdict=ok
    [ "$result" = "$expected" ] || { verdict=UNEXPECTED; failed=1; }
    [ "$result" != broken ] || { tail -n 20 "$work/$name/out.log"; exit 2; }
    printf '%-10s %-25s %-30s %-9s %s\n' "$verdict" "$name" "$invariant" "$result" "$states"
done <<< "$cases"
[ "$found" -eq 1 ] || { echo "No case named '$1'." >&2; exit 2; }
exit "$failed"
