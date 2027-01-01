#!/usr/bin/env bash
# Shows that run.sh can fail and can pass, on a scratch copy of the working tree, never on the checkout.
# Each file in mutations/ breaks product code that is right today, so run.sh must report a new violation.
# diagnostics/resolve-all-findings removes the causes of all known findings, so run.sh must pass.
# Arguments: some of those names. Exit 0: all as expected. Exit 1: one was not. Exit 2: something did not run.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
skill=".github/skills/profile-slice-validation"
tree="$here/.scratch/tree"
log="$here/.scratch/mutate.log"
trap 'rm -rf "$here/.scratch"' EXIT
rm -rf "$tree" && mkdir -p "$tree"
(cd "$root" && git ls-files -z -co --exclude-standard -- src eng build "$skill" ':(glob)*' \
    | tar --null --ignore-failed-read -T - -cf -) | tar -xf - -C "$tree"
[ $# -gt 0 ] || set -- closed-allows-other-items open-at-end-allows-items-anywhere max-allows-one-more \
    min-ignored-when-empty any-discriminator-is-enough ordered-not-read other-item-resets-order resolve-all-findings

unexpected=0
for name in "$@"; do
    folder=mutations
    expected=3
    size=2
    pattern='^NEW +new '
    case "$name" in
        closed-allows-other-items | open-at-end-allows-items-anywhere | max-allows-one-more) ;;
        min-ignored-when-empty | any-discriminator-is-enough | ordered-not-read) ;;
        # Needs an item between two others.
        other-item-resets-order) size=3 ;;
        resolve-all-findings) folder=diagnostics; expected=0; size=3; pattern='^PASS$' ;;
        *) echo "Unknown patch $name." >&2; exit 2 ;;
    esac
    patch --quiet --fuzz=0 -p1 -d "$tree" <"$here/$folder/$name.patch" || exit 2
    status=0
    "$tree/$skill/run.sh" "$size" >"$log" 2>&1 || status=$?
    patch --quiet --reverse --fuzz=0 -p1 -d "$tree" <"$here/$folder/$name.patch"
    [ "$status" -ne 2 ] || { tail -n 20 "$log"; exit 2; }
    if [ "$status" -eq "$expected" ] && grep -qE "$pattern" "$log"; then
        echo "AS EXPECTED  $name (exit $status)"
    else
        echo "UNEXPECTED   $name (exit $status)"
        unexpected=1
    fi
    grep -E -A4 "$pattern" "$log" || true
    grep -E '^(BOUND|FAIL)' "$log" || true
done
exit "$unexpected"
