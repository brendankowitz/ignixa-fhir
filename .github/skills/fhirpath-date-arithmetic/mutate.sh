#!/usr/bin/env bash
# Shows that run.sh can fail and can pass, on a scratch copy of the working tree, never on the checkout.
# Each file in mutations/ breaks product code that is right today, so run.sh must report the new violation named here.
# diagnostics/resolve-all-findings removes the causes of all known findings, so run.sh must pass.
# Arguments: some of those names. Exit 0: all as expected. Exit 1: one was not. Exit 2: something did not run.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
skill=".github/skills/fhirpath-date-arithmetic"
tree="$here/.scratch/tree"
log="$here/.scratch/mutate.log"
trap 'rm -rf "$here/.scratch"' EXIT
rm -rf "$tree" && mkdir -p "$tree"
(cd "$root" && git ls-files -z -co --exclude-standard -- src eng build "$skill" ':(glob)*' \
    | tar --null --ignore-failed-read -T - -cf -) | tar -xf - -C "$tree"
[ $# -gt 0 ] || set -- year-is-360-days keep-fraction-of-hour week-is-five-days month-is-30-days \
    drop-fraction-of-second ignore-unsupported-unit resolve-all-findings

unexpected=0
for name in "$@"; do
    folder=mutations
    expected=3
    case "$name" in
        # A wrong answer on a value that is right today, in the part of the bound the patch breaks.
        year-is-360-days) pattern='^NEW +calendar Date\(Year\)' ;;
        keep-fraction-of-hour) pattern='^NEW +calendar DateTime\(Minute\)' ;;
        week-is-five-days) pattern='^NEW +calendar Date\(Day\)' ;;
        month-is-30-days) pattern='^NEW +calendar Date\(Month\)' ;;
        drop-fraction-of-second) pattern='^NEW +fraction DateTime\(Millisecond\)' ;;
        ignore-unsupported-unit) pattern='^NEW +calendar Date\(Day\)' ;;
        resolve-all-findings) folder=diagnostics; expected=0; pattern='^PASS$' ;;
        *) echo "Unknown patch $name." >&2; exit 2 ;;
    esac
    patch --quiet --fuzz=0 -p1 -d "$tree" <"$here/$folder/$name.patch" || exit 2
    status=0
    "$tree/$skill/run.sh" >"$log" 2>&1 || status=$?
    patch --quiet --reverse --fuzz=0 -p1 -d "$tree" <"$here/$folder/$name.patch"
    [ "$status" -ne 2 ] || { tail -n 20 "$log"; exit 2; }
    if [ "$status" -eq "$expected" ] && grep -qE "$pattern" "$log"; then
        echo "AS EXPECTED  $name (exit $status)"
    else
        echo "UNEXPECTED   $name (exit $status)"
        unexpected=1
    fi
    grep -E -A1 "$pattern" "$log"
    grep -E '^FAIL' "$log" || true
done
exit "$unexpected"
