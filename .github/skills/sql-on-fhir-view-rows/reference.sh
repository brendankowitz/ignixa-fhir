#!/usr/bin/env bash
# Checks the oracle, not the product: compares its rows with those of the sql-on-fhir.js reference runner that the
# conformance fixtures come from, on the same views and fewer resources. Runs its src/index.js with stand-ins for FHIRPath and schema
# validation. Needs Node.js and the sql-on-fhir-tests submodule.
# Exit 0: they agree. Exit 1: they differ. Exit 2: something did not run.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
source="$root/test/Ignixa.SqlOnFhir.Tests/sql-on-fhir-tests/sof-js"
work="$here/.scratch/reference"
[ -f "$source/src/index.js" ] || { echo "Run: git submodule update --init test/Ignixa.SqlOnFhir.Tests/sql-on-fhir-tests" >&2; exit 2; }
trap 'rm -rf "$here/.scratch"' EXIT
rm -rf "$work" && mkdir -p "$work"
cp "$here"/reference/*.js "$here/reference/compare.mjs" "$source/src/index.js" "$work/"
echo '{"type":"module"}' >"$work/package.json"
dotnet build "$here/verifier" -c Release -v quiet --nologo -p:DisableGitVersion=true || exit 2
dotnet "$here/verifier/bin/Release/net10.0/SqlOnFhirViewRowsVerifier.dll" --cases | node "$work/compare.mjs"
