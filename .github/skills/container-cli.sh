# Sourced by the skill scripts that start a throwaway SQL Server. Defines container_cli, which takes the docker
# subcommands those scripts use (run, logs, exec, port, rm).
#
# It runs Docker when the Docker daemon answers. Otherwise, inside WSL, it runs WSL containers (wslc.exe). wslc publishes
# ports on Windows, so a script in WSL reaches 127.0.0.1 only with networkingMode=mirrored in .wslconfig. With WSL's
# default net.ipv4.tcp_tw_reuse=2, that route reset 172 of 30,000 new SQL Server connections during the pre-login
# handshake, against 1 of 20,000 from Windows, and a replay that opens many connections then gave no answer. With
# tcp_tw_reuse=0 it reset none of 20,000, so the helper asks for that setting.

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
    if [ "$(cat /proc/sys/net/ipv4/tcp_tw_reuse)" != 0 ]; then
        echo "WSL reuses closed loopback ports early, which resets some SQL Server connections, so a replay may give no" \
            "answer. To avoid that until WSL restarts: sudo sysctl -w net.ipv4.tcp_tw_reuse=0" >&2
    fi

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
