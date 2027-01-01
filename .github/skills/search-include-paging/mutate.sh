#!/usr/bin/env bash
# Proves the check can pass and can fail, on a scratch copy of the working tree, never on the checkout.
# 1. Applies diagnostics/*.patch, which remove the known findings, and expects a full pass.
# 2. On top of those, applies each mutations/*.patch (or those named) alone, and expects a violation.
# Exit 0 only if both hold.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
skill=".github/skills/search-include-paging"
scratch="$here/.scratch/tree"
trap 'rm -rf "$here/.scratch"' EXIT
rm -rf "$here/.scratch"
mkdir -p "$scratch"
(cd "$root" && git ls-files -z -co --exclude-standard -- src eng build "$skill" .github/skills/container-cli.sh ':(glob)*' \
    | tar --null --ignore-failed-read -T - -cf -) | tar -xf - -C "$scratch"

if [ $# -eq 0 ]; then
    set -- "$here"/mutations/*.patch
fi

for diagnostic in "$here"/diagnostics/*.patch; do
    [ -e "$diagnostic" ] || continue
    status=0
    "$scratch/$skill/run.sh" --first >"$here/.scratch/log" 2>&1 || status=$?
    echo "exit $status before $(basename "$diagnostic" .patch): $(grep -E '^  [A-Z].*violations' "$here/.scratch/log" | sed 's/:.*//' | paste -sd ';')"
    patch --quiet --fuzz=0 -p1 -d "$scratch" <"$diagnostic"
done

if ! "$scratch/$skill/run.sh" >"$here/.scratch/log" 2>&1; then
    echo "NO PASS with the diagnostics applied, so the mutations would prove nothing:"
    tail -n 40 "$here/.scratch/log"
    exit 1
fi
grep -E '^(PASS|[0-9]+ searches)' "$here/.scratch/log"

survived=0
for mutation in "$@"; do
    name="$(basename "$mutation" .patch)"
    patch --quiet --fuzz=0 -p1 -d "$scratch" <"$mutation"
    status=0
    "$scratch/$skill/run.sh" --first >"$here/.scratch/log" 2>&1 || status=$?
    patch --quiet --reverse --fuzz=0 -p1 -d "$scratch" <"$mutation"
    if [ "$status" -eq 1 ]; then
        echo "CAUGHT   $name"
        sed -n '/^FAIL/,$p' "$here/.scratch/log" | head -n 9
    else
        echo "NOT CAUGHT ($status) $name"
        tail -n 8 "$here/.scratch/log"
        survived=1
    fi
done

exit "$survived"
