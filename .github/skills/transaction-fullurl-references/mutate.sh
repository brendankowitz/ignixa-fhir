#!/usr/bin/env bash
# Shows that run.sh can fail and can pass, on a scratch copy of the working tree, never on the checkout.
# Each file in mutations/ breaks product code that works today, so run.sh must report the new violation named here.
# diagnostics/resolve-every-fullurl resolves every link in the bound, so run.sh must pass.
# Arguments: some of those names. Exit 0: all as expected. Exit 1: one was not. Exit 2: something did not run.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
skill=".github/skills/transaction-fullurl-references"
tree="$here/.scratch/tree"
log="$here/.scratch/mutate.log"
trap 'rm -rf "$tree"' EXIT
rm -rf "$tree" && mkdir -p "$tree"
(cd "$root" && git ls-files -z -co --exclude-standard -- src eng build "$skill" .github/skills/container-cli.sh ':(glob)*' \
    | tar --null --ignore-failed-read -T - -cf -) | tar -xf - -C "$tree"
[ $# -gt 0 ] || set -- keep-planned-id keep-old-index resolve-earlier-entries-only resolve-every-fullurl

unexpected=0
for name in "$@"; do
    folder=mutations
    expected=3
    case "$name" in
        keep-planned-id) pattern='^NEW +uuid subject WrongTarget' ;;
        keep-old-index) pattern='^NEW +uuid subject NotIndexed' ;;
        resolve-earlier-entries-only) pattern='^NEW +uuid cycle Unresolved' ;;
        resolve-every-fullurl) folder=diagnostics; expected=0; pattern='^PASS$' ;;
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
    grep -E '^(NEW|PASS|FAIL|[0-9]+ transactions)' "$log"
done
exit "$unexpected"
