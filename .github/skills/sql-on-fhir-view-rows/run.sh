#!/usr/bin/env bash
# Evaluates every view in the bound on every resource in the bound with the production SqlOnFhirEvaluator, and compares
# the rows with the specification's.
# Exit 0: no violation. Exit 1: exactly the violations in known-findings.txt. Exit 3: a new or changed violation.
# Exit 2: something did not run: no answer.
# Argument: the most selection structures in a view, 3 or 4 (default 4).
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
case "${1:-4}" in 3 | 4) ;; *) echo "The argument is 3 or 4." >&2; exit 2 ;; esac
dotnet build "$here/verifier" -c Release -v quiet --nologo -p:DisableGitVersion=true || exit 2
status=0
dotnet "$here/verifier/bin/Release/net10.0/SqlOnFhirViewRowsVerifier.dll" "$here/known-findings.txt" "${1:-4}" || status=$?
case "$status" in 0 | 1 | 3) exit "$status" ;; *) exit 2 ;; esac
