#!/usr/bin/env bash
# Proves the replay notices a broken server, on a scratch copy of the working tree, never on the checkout.
# Runs the row-versioned searches, which must pass, then again with each mutations/*.patch (or those named) alone,
# which must fail on a missing patient. Exit 0: both held. Exit 1: one did not. Exit 2: something did not run.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
skill=".github/skills/search-during-update"
tree="$here/.scratch/tree"
log="$tree/$skill/.scratch/replay.log"
trap 'rm -rf "$tree"' EXIT
rm -rf "$tree" && mkdir -p "$tree"
(cd "$root" && git ls-files -z -co --exclude-standard -- src eng build test "$skill" .github/skills/container-cli.sh ':(glob)*' \
    | tar --null --ignore-failed-read -T - -cf -) | tar -xf - -C "$tree"
[ $# -gt 0 ] || set -- "$here"/mutations/*.patch

replay() {
    status=0
    "$tree/$skill/replay.sh" --filter "DisplayName~rowVersioning: True&DisplayName~ReturnedOnce|DisplayName~rowVersioning: True&DisplayName~ReturnsItOnce" \
        >"$here/.scratch/mutate.log" 2>&1 || status=$?
    [ "$status" -ne 2 ] || { tail -n 20 "$here/.scratch/mutate.log"; exit 2; }
}

replay
[ "$status" -eq 0 ] || { echo "The unmutated searches failed, so the mutations would prove nothing:"; cat "$here/.scratch/mutate.log"; exit 1; }
echo "PASS     unmutated"

survived=0
for mutation in "$@"; do
    name="$(basename "$mutation" .patch)"
    patch --quiet --fuzz=0 -p1 -d "$tree" <"$mutation"
    replay
    patch --quiet --reverse --fuzz=0 -p1 -d "$tree" <"$mutation"
    if grep -qE '^ 4\. That search returned \[\]|^ [0-9]+ searches.*: [1-9][0-9]* returned nothing' "$log"; then
        echo "CAUGHT   $name"
        grep -E '^ 4\. That search returned \[\]|^ [0-9]+ searches.*: [1-9][0-9]* returned nothing' "$log"
    else
        echo "NOT CAUGHT ($status) $name"
        cat "$here/.scratch/mutate.log"
        survived=1
    fi
done
exit "$survived"
