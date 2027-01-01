#!/usr/bin/env bash
# Imports synthetic patients through $import on the real server and a throwaway SQL Server, then compares what is stored
# with the input file. Arguments: any of uninterrupted, crash, shutdown (default: all three).
# Exit 0: every import was correct. Exit 1: one was not; read which. Exit 2: something did not run: no answer.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
work="$here/.scratch/replay"
# mcr.microsoft.com/mssql/server:2025-CU2-GDR1-ubuntu-22.04, the tag docker-compose.test.yml uses.
image="mcr.microsoft.com/mssql/server@sha256:5ab08dea5af8a9f3ebf207b71a08f235bd465d5046e6d9504281e2b04d9b1149"
[ $# -gt 0 ] || set -- uninterrupted crash shutdown

dotnet build "$here/replay" -c Release -v quiet --nologo -p:DisableGitVersion=true || exit 2
rm -rf "$work" && mkdir -p "$work"
container=""
trap '[ -z "$container" ] || container_cli rm -f "$container" >/dev/null; rm -rf "$work/blobs"' EXIT

if [ -z "${TEST_SQL_CONNECTION_STRING:-}" ]; then
    . "$here/../container-cli.sh" || exit 2
    MSSQL_SA_PASSWORD="Aa1-$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')"
    export MSSQL_SA_PASSWORD
    # This image hangs in its own collation change in half or more of cold starts, so a hung server is replaced.
    for attempt in $(seq 12); do
        [ -z "$container" ] || container_cli rm -f "$container" >/dev/null
        container="$(container_cli run -d --rm --memory 3g -p 127.0.0.1::1433 -e ACCEPT_EULA=Y -e MSSQL_PID=Developer \
            -e MSSQL_MEMORY_LIMIT_MB=2048 -e MSSQL_COLLATION=Latin1_General_100_CI_AS_SC_UTF8 \
            -e MSSQL_SA_PASSWORD "$image")" || exit 2
        timeout 45 bash -c 'until container_cli logs "$1" 2>&1 | grep "default collation was successfully changed" >/dev/null
            do sleep 1; done' _ "$container" && break
        [ "$attempt" -lt 12 ] || { echo "SQL Server did not start in 12 attempts." >&2; exit 2; }
        echo "SQL Server hung while starting; replacing it." >&2
    done
    container_cli exec "$container" bash -c '/opt/mssql-tools18/bin/sqlcmd -S localhost -C -l 30 -U sa -P "$MSSQL_SA_PASSWORD" -Q "SELECT 1" -b' \
        >/dev/null || exit 2
    port="$(container_cli port "$container" 1433/tcp | head -n 1 | sed 's/.*://')" && [ -n "$port" ] || exit 2
    export TEST_SQL_CONNECTION_STRING="Server=127.0.0.1,$port;User ID=sa;Password=$MSSQL_SA_PASSWORD;TrustServerCertificate=True"
fi

status=0
dotnet "$here/replay/bin/Release/net10.0/ImportFileRedeliveryReplay.dll" \
    "$(dirname "$(find "$root/src/Application/Ignixa.Web/bin/Release" -name Ignixa.Web.dll | head -n 1)")" "$work" "$@" || status=$?
[ "$status" -le 1 ] || exit 2
exit "$status"
