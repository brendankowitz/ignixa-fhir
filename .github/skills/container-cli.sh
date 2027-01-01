# Sourced by the skill scripts that start a throwaway SQL Server. Defines container_cli, which takes the docker
# subcommands those scripts use (run, logs, exec, port, rm).
#
# It runs Docker when the Docker daemon answers. Otherwise, inside WSL, it runs WSL containers (wslc.exe). wslc publishes
# ports on Windows, so a script in WSL reaches 127.0.0.1 only with networkingMode=mirrored in .wslconfig. After the first
# few thousand connections, that route resets about 1 in 200 new ones during SQL Server's pre-login handshake, against
# about 1 in 20,000 from Windows. A replay that opens many connections can then end with no answer; run it again, or use
# Docker.

wslc_exe="$(command -v wslc.exe || echo "/mnt/c/Program Files/WSL/wslc.exe")"

if { command -v docker && docker info; } >/dev/null 2>&1 || [ ! -x "$wslc_exe" ]; then
    container_cli() { docker "$@"; }
elif [ "$(wslinfo --networking-mode 2>/dev/null)" != mirrored ]; then
    container_cli() {
        echo "Docker is not running, and WSL containers need networkingMode=mirrored under [wsl2] in .wslconfig" \
            "(then wsl --shutdown). Or set the connection string variable named in SKILL.md." >&2
        return 2
    }
else
    # A Windows program sees only the variables WSLENV names, and ends its output lines with CR.
    export WSLENV="MSSQL_SA_PASSWORD${WSLENV:+:$WSLENV}"
    container_cli() {
        if [ "$1" = port ]; then
            # Prints the first published port as docker port does; the scripts publish only one.
            "$wslc_exe" inspect "$2" | tr -d '\r' | sed -n 's/.*"HostPort": *"\([0-9]*\)".*/127.0.0.1:\1/p' | head -n 1
        else
            "$wslc_exe" "$@" | tr -d '\r'
        fi
    }
fi

export wslc_exe
export -f container_cli
