#!/usr/bin/env bash
# Pages through every bounded query on every bounded graph. Exit 0: pass. Exit 1: property violated. Other: did not run.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
# mcr.microsoft.com/mssql/server:2025-CU2-GDR1-ubuntu-22.04, the tag docker-compose.test.yml uses.
image="mcr.microsoft.com/mssql/server@sha256:5ab08dea5af8a9f3ebf207b71a08f235bd465d5046e6d9504281e2b04d9b1149"

dotnet build "$here/verifier" -c Release -v quiet --nologo -p:DisableGitVersion=true || exit 2

if [ -z "${IGNIXA_PAGING_SQL:-}" ]; then
    . "$here/../container-cli.sh" || exit 2
    MSSQL_SA_PASSWORD="Aa1-$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')"
    export MSSQL_SA_PASSWORD
    container="$(container_cli run -d --rm --memory 3g -p 127.0.0.1::1433 \
        -e ACCEPT_EULA=Y -e MSSQL_PID=Developer -e MSSQL_MEMORY_LIMIT_MB=2048 -e MSSQL_SA_PASSWORD "$image")" || exit 2
    trap 'container_cli rm -f "$container" >/dev/null' EXIT
    port="$(container_cli port "$container" 1433/tcp | head -n 1 | sed 's/.*://')" && [ -n "$port" ] || exit 2
    export IGNIXA_PAGING_SQL="Server=127.0.0.1,$port;User ID=sa;Password=$MSSQL_SA_PASSWORD;TrustServerCertificate=True;Connect Timeout=5"
fi

dotnet "$here/verifier/bin/Release/net10.0/SearchIncludePagingVerifier.dll" "$root" "$@"
