#!/usr/bin/env bash
# Runs the unmodified server against a throwaway SQL Server, with searches that overlap an update.
# Exit 0: every search returned each patient once. Exit 1: a replay failed an assertion; read which (SKILL.md lists the
# expected ones). Exit 2: the build, the database or the server did not run.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
# mcr.microsoft.com/mssql/server:2025-CU2-GDR1-ubuntu-22.04, the tag docker-compose.test.yml uses.
image="mcr.microsoft.com/mssql/server@sha256:5ab08dea5af8a9f3ebf207b71a08f235bd465d5046e6d9504281e2b04d9b1149"

dotnet build "$here/replay" -c Release -v quiet --nologo -p:DisableGitVersion=true || exit 2

if [ -z "${TEST_SQL_CONNECTION_STRING:-}" ]; then
    . "$here/../container-cli.sh" || exit 2
    MSSQL_SA_PASSWORD="Aa1-$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')"
    export MSSQL_SA_PASSWORD
    container=""
    trap '[ -z "$container" ] || container_cli rm -f "$container" >/dev/null' EXIT
    # This image hangs in its own collation change in about half of cold starts, so a hung server is replaced.
    for attempt in 1 2 3 4 5 6; do
        [ -z "$container" ] || container_cli rm -f "$container" >/dev/null
        container="$(container_cli run -d --rm --memory 3g -p 127.0.0.1::1433 -e ACCEPT_EULA=Y -e MSSQL_PID=Developer \
            -e MSSQL_MEMORY_LIMIT_MB=2048 -e MSSQL_COLLATION=Latin1_General_100_CI_AS_SC_UTF8 \
            -e MSSQL_SA_PASSWORD "$image")" || exit 2
        timeout 45 bash -c 'until container_cli logs "$1" 2>&1 | grep "default collation was successfully changed" >/dev/null
            do sleep 1; done' _ "$container" && break
        [ "$attempt" -lt 6 ] || { echo "SQL Server did not start in 6 attempts." >&2; exit 2; }
        echo "SQL Server hung while starting; replacing it." >&2
    done
    container_cli exec "$container" bash -c '/opt/mssql-tools18/bin/sqlcmd -S localhost -C -l 30 -U sa -P "$MSSQL_SA_PASSWORD" -Q "SELECT 1" -b' \
        >/dev/null || exit 2
    port="$(container_cli port "$container" 1433/tcp | head -n 1 | sed 's/.*://')" && [ -n "$port" ] || exit 2
    export TEST_SQL_CONNECTION_STRING="Server=127.0.0.1,$port;User ID=sa;Password=$MSSQL_SA_PASSWORD;TrustServerCertificate=True"
fi

mkdir -p "$here/.scratch"
log="$here/.scratch/replay.log"
status=0
dotnet test "$here/replay" -c Release --no-build --nologo --logger "console;verbosity=detailed" -p:DisableGitVersion=true "$@" \
    > "$log" 2>&1 || status=1
grep -E '^\s+(Passed|Failed) Ignixa|^ [0-9]\. |^ [0-9]+ (searches|overlapping pairs)|^(Total tests| +Passed:| +Failed:)' "$log" || exit 2
# Only failed assertions are violations. Any other failure, such as a refused login while a server starts, is no answer.
[ "$status" -eq 0 ] || awk '/^  Failed / { failed++ } /^  Error Message:/ { getline; asserted += $1 == "Shouldly.ShouldAssertException" }
    END { exit !(failed > 0 && asserted == failed) }' "$log" || exit 2
exit "$status"
