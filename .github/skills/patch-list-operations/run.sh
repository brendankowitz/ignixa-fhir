#!/usr/bin/env bash
# Exit codes: 0 nothing found, 1 exactly the known findings, 2 did not run, 3 something new or changed.
# Options: --probe prints single operations and what the server saves; --accept rewrites known-findings.txt.
set -uo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
if ! dotnet build verifier/PatchListOperationsVerifier.csproj -c Release -v quiet --nologo -p:DisableGitVersion=true; then
  echo "DID NOT RUN: the build failed."
  exit 2
fi
program=verifier/bin/Release/net10.0/PatchListOperationsVerifier.dll
if [[ "${1:-}" == "--probe" ]]; then
  dotnet "$program" --probe
  code=$?
else
  dotnet "$program" "$PWD/known-findings.txt" "$@"
  code=$?
fi
case $code in 0|1|3) exit $code ;; *) echo "DID NOT RUN: exit code $code."; exit 2 ;; esac
