#!/usr/bin/env bash
# Validates every telecom array in the bound against every sliced Patient profile in the bound with the production
# validator at Full depth, and compares the broken slicing rules with those of the R4 specification.
# Exit 0: no violation. Exit 1: exactly the violations in known-findings.txt. Exit 3: a new or changed violation.
# Exit 2: something did not run: no answer.
# Argument: the most items in an array, 2 or 3 (default 3).
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
case "${1:-3}" in 2 | 3) ;; *) echo "The argument is 2 or 3." >&2; exit 2 ;; esac
dotnet build "$here/verifier" -c Release -v quiet --nologo -p:DisableGitVersion=true || exit 2
status=0
dotnet "$here/verifier/bin/Release/net10.0/ProfileSliceValidationVerifier.dll" "$here/known-findings.txt" "${1:-3}" || status=$?
case "$status" in 0 | 1 | 3) exit "$status" ;; *) exit 2 ;; esac
