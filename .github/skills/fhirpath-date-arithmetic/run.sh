#!/usr/bin/env bash
# Evaluates every date/time sum in the bound with the production FHIRPath parser and interpreter, and compares each
# answer with the specification's.
# Exit 0: no violation. Exit 1: exactly the violations in known-findings.txt. Exit 3: a new or changed violation.
# Exit 2: something did not run: no answer.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
dotnet build "$here/verifier" -c Release -v quiet --nologo -p:DisableGitVersion=true || exit 2
status=0
dotnet "$here/verifier/bin/Release/net10.0/FhirPathDateArithmeticVerifier.dll" "$here/known-findings.txt" || status=$?
case "$status" in 0 | 1 | 3) exit "$status" ;; *) exit 2 ;; esac
