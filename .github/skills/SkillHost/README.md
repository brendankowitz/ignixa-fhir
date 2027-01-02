# Running the skill scripts

Each skill's scripts are .NET file-based programs that share this project. From the repository root, with the .NET SDK
from `global.json`, on Windows or Linux, including WSL:

```shell
dotnet run .github/skills/<skill>/<script>.cs [arguments]
```

Run one script at a time per checkout. Concurrent builds can lock shared MSBuild output files.

## Exit codes

0 and 1, and 3 where a skill keeps known findings, are answers; 2 means the check did not run, and says why. A run
stopped with Ctrl+C cleans up and exits 2, whatever its programs returned; a second Ctrl+C ends it at once. `dotnet run`
itself exits 1 when a script does not compile, after printing the build errors: that is no answer either.

`Mutations.Check` runs the unmodified copy once per selected argument list, even for a single named patch.
Known findings are allowed. New or changed findings, or a result that already matches a selected patch, stop the
run with exit 1 before any patch is applied. A baseline that gives no answer stops it with exit 2.

## Containers

Scripts that need SQL Server start a throwaway one in a container pinned by digest, bound to 127.0.0.1, and remove it
when they end or are stopped with Ctrl+C. The TLC models run Java in a container with no network. Both use Docker when
its daemon answers, and otherwise WSL containers (`wslc.exe`):

- On Windows, WSL containers publish their ports on Windows, and nothing else is needed.
- Inside WSL, the published ports are reachable only with `networkingMode=mirrored` under `[wsl2]` in `.wslconfig`
  (then `wsl --shutdown`). WSL's default `net.ipv4.tcp_tw_reuse=2` then resets some new SQL Server connections: 172 of
  30,000, against none of 20,000 with `0`. Run `sudo sysctl -w net.ipv4.tcp_tw_reuse=0` first; it lasts until WSL
  restarts.

To use a SQL Server you already have, set the connection string variable the skill names. It must allow creating
databases.
