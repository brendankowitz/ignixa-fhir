#!/usr/bin/env bash
# Checks the oracle, not the product: compares its valid or invalid with Firely's validator on the differential profiles.
# Exit 0: all agree. Exit 1: some differ. Exit 2: something did not run.
# Argument: the most items in an array, 1 to 3 (default 2).
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
case "${1:-2}" in 1 | 2 | 3) ;; *) echo "The argument is 1, 2 or 3." >&2; exit 2 ;; esac
dotnet build "$here/reference" -c Release -v quiet --nologo || exit 2
status=0
dotnet "$here/reference/bin/Release/net10.0/Reference.dll" "${1:-2}" || status=$?
case "$status" in 0 | 1) exit "$status" ;; *) exit 2 ;; esac
