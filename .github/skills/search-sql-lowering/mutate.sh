#!/usr/bin/env bash
# Proves the check can fail. Applies each mutations/*.patch (or those named) to a scratch copy of the working
# tree, never to the checkout, and runs run.sh there. Exit 0 only if every mutation makes the check report a violation.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
scratch="$here/.scratch/tree"
trap 'rm -rf "$here/.scratch"' EXIT
rm -rf "$here/.scratch"
mkdir -p "$scratch"
(cd "$root" && git ls-files -z -co --exclude-standard -- src eng build .github/skills/search-sql-lowering .github/skills/container-cli.sh ':(glob)*' \
    | tar --null --ignore-failed-read -T - -cf -) | tar -xf - -C "$scratch"

if [ $# -eq 0 ]; then
    set -- "$here"/mutations/*.patch
fi

survived=0
for mutation in "$@"; do
    name="$(basename "$mutation" .patch)"
    patch --quiet --fuzz=0 -p1 -d "$scratch" <"$mutation"
    status=0
    "$scratch/.github/skills/search-sql-lowering/run.sh" >"$here/.scratch/$name.log" 2>&1 || status=$?
    patch --quiet --reverse --fuzz=0 -p1 -d "$scratch" <"$mutation"
    if [ "$status" -eq 1 ]; then
        echo "CAUGHT   $name"
        sed -n '/^FAIL/,/must return/p' "$here/.scratch/$name.log" | head -n 12
    else
        echo "NOT CAUGHT ($status) $name"
        tail -n 8 "$here/.scratch/$name.log"
        survived=1
    fi
done

exit "$survived"
