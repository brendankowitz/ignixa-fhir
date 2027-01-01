#!/usr/bin/env bash
# Shows that replay.sh can fail and can pass, on a scratch copy of the working tree, never on the checkout.
# break-drop-last-line-of-batch must lose lines in an uninterrupted import; fix-id-from-line must remove the duplicate
# patients after a crash but not the overwrites; fix-skip-written-lines must make the crash correct.
# Arguments: some of those names. Exit 0: all as expected. Exit 1: one was not. Exit 2: something did not run.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
skill=".github/skills/import-file-redelivery"
tree="$here/.scratch/tree"
log="$here/.scratch/mutate.log"
trap 'rm -rf "$tree"' EXIT
rm -rf "$tree" && mkdir -p "$tree"
(cd "$root" && git ls-files -z -co --exclude-standard -- src eng build "$skill" .github/skills/container-cli.sh ':(glob)*' \
    | tar --null --ignore-failed-read -T - -cf -) | tar -xf - -C "$tree"
[ $# -gt 0 ] || set -- break-drop-last-line-of-batch fix-id-from-line fix-skip-written-lines

unexpected=0
for name in "$@"; do
    case "$name" in
        break-drop-last-line-of-batch) scenarios=(uninterrupted); expected=1; pattern='^WRONG .*missing [1-9]' ;;
        fix-id-from-line) scenarios=(crash); expected=1; pattern='^WRONG .*missing 0, .*twice or more 0, .*extra version [1-9].*LOST' ;;
        fix-skip-written-lines) scenarios=(uninterrupted crash); expected=0; pattern='^CORRECT crash' ;;
        *) echo "Unknown patch $name." >&2; exit 2 ;;
    esac
    patch --quiet --fuzz=0 -p1 -d "$tree" <"$here/mutations/$name.patch" || exit 2
    status=0
    "$tree/$skill/replay.sh" "${scenarios[@]}" >"$log" 2>&1 || status=$?
    patch --quiet --reverse --fuzz=0 -p1 -d "$tree" <"$here/mutations/$name.patch"
    [ "$status" -ne 2 ] || { tail -n 20 "$log"; exit 2; }
    if [ "$status" -eq "$expected" ] && grep -qE "$pattern" "$log"; then
        echo "AS EXPECTED  $name"
    else
        echo "UNEXPECTED   $name (exit $status)"
        unexpected=1
    fi
    grep -E '^(CORRECT|WRONG)' "$log"
done
exit "$unexpected"
