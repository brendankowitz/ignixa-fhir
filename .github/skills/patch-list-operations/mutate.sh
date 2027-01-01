#!/usr/bin/env bash
# Shows that run.sh can fail and can pass, on a scratch copy of the working tree, never on the checkout.
# Each file in mutations/ breaks product code that is right today, so run.sh must report the new violation named here.
# diagnostics/resolve-all-findings removes the causes of all known findings, so run.sh must pass.
# Arguments: some of those names. Exit 0: all as expected. Exit 1: one was not. Exit 2: something did not run.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
skill=".github/skills/patch-list-operations"
tree="$here/.scratch/tree"
log="$here/.scratch/mutate.log"
trap 'rm -rf "$here/.scratch"' EXIT
rm -rf "$tree" && mkdir -p "$tree"
(cd "$root" && git ls-files -z -co --exclude-standard -- src eng build "$skill" ':(glob)*' \
    | tar --null --ignore-failed-read -T - -cf -) | tar -xf - -C "$tree"
[ $# -gt 0 ] || set -- insert-one-late insert-past-end-appends delete-last-element replace-keeps-old \
    reverse-operations keep-cached-views resolve-all-findings

unexpected=0
for name in "$@"; do
    folder=mutations
    expected=3
    case "$name" in
        insert-one-late) pattern='NEW .*telecom \| Insert: saved another list' ;;
        insert-past-end-appends) pattern='NEW .*telecom \| Insert: saved a patch that must be refused' ;;
        delete-last-element) pattern='NEW .*telecom \| Delete: saved another list' ;;
        replace-keeps-old) pattern='NEW .*telecom \| Replace: saved another list' ;;
        # Right for one operation, wrong for a sequence.
        reverse-operations) pattern='NEW .*telecom \| .*\]: [^>]*; ' ;;
        keep-cached-views) pattern='NEW .*telecom \| .*\]: [^>]*; ' ;;
        resolve-all-findings) folder=diagnostics; expected=0; pattern='^PASS' ;;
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
    grep -m1 -E "$pattern" "$log" || true
done
exit "$unexpected"
