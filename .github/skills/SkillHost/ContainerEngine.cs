using System.Globalization;
using System.Text.RegularExpressions;

namespace Ignixa.Skills;

/// <summary>
/// Docker when its daemon answers, otherwise WSL containers (wslc.exe), run from Windows or from inside WSL.
/// </summary>
/// <remarks>
/// wslc publishes ports on Windows, so from inside WSL they are reachable on 127.0.0.1 only with networkingMode=mirrored.
/// With WSL's default net.ipv4.tcp_tw_reuse=2 that route reset 172 of 30,000 new SQL Server connections during the
/// pre-login handshake, against 1 of 20,000 from Windows; with tcp_tw_reuse=0 it reset none of 20,000.
/// </remarks>
public sealed partial class ContainerEngine
{
    private readonly string _program;
    private readonly bool _windowsProgramInWsl;

    private ContainerEngine(string program, bool windowsProgramInWsl)
    {
        _program = program;
        _windowsProgramInWsl = windowsProgramInWsl;
    }

    /// <param name="publishesPorts">Whether the caller connects to a published port, which from inside WSL needs mirrored networking.</param>
    public static ContainerEngine Find(bool publishesPorts)
    {
        string? docker = Proc.Which(OperatingSystem.IsWindows() ? "docker.exe" : "docker");
        if (docker is not null && Proc.Run(docker, ["info"], Proc.Quiet) == 0)
        {
            return new(docker, windowsProgramInWsl: false);
        }

        string wslc = Proc.Which("wslc.exe") ?? InstalledWslc() ?? throw new NoAnswerException(
            "Neither Docker nor WSL containers (wslc.exe) answered. Start Docker or install WSL containers; for a database,"
            + " the connection string variable named in SKILL.md can point at a server instead.");
        if (OperatingSystem.IsWindows())
        {
            return new(wslc, windowsProgramInWsl: false);
        }

        if (publishesPorts)
        {
            RequireMirroredNetworking();
        }

        return new(wslc, windowsProgramInWsl: true);
    }

    /// <summary>Starts a detached container and returns its id.</summary>
    public string Start(IEnumerable<string> runArguments, IReadOnlyDictionary<string, string> environment)
    {
        (int status, string output) = Proc.Capture(_program, ["run", "-d", .. runArguments], Options(environment));
        string? id = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        return status == 0 && id is not null ? id : throw new NoAnswerException($"{_program} run failed with exit code {status}.");
    }

    /// <summary>Runs a container to completion with <paramref name="input"/> as its standard input.</summary>
    public int Run(IEnumerable<string> runArguments, ReadOnlyMemory<byte> input, TextWriter output) =>
        Proc.Run(_program, ["run", .. runArguments], new() { Input = input, Output = output, Errors = output });

    public string Logs(string container)
    {
        using StringWriter logs = new(CultureInfo.InvariantCulture);
        Proc.Run(_program, ["logs", container], new() { Output = logs, Errors = logs });
        return logs.ToString();
    }

    public int Exec(string container, IEnumerable<string> command) =>
        Proc.Run(_program, ["exec", container, .. command], new() { Output = TextWriter.Null });

    public int HostPort(string container)
    {
        (int status, string inspection) = Proc.Capture(_program, ["inspect", container]);
        Match port = HostPortPattern().Match(inspection);
        return status == 0 && port.Success
            ? int.Parse(port.Groups[1].Value, CultureInfo.InvariantCulture)
            : throw new NoAnswerException($"Could not read the published port of container {container}.");
    }

    public void Remove(string container)
    {
        if (Proc.Run(_program, ["rm", "-f", container], new() { Output = TextWriter.Null, Cleanup = true }) != 0)
        {
            Console.Error.WriteLine($"Could not remove container {container}. Remove it with: \"{_program}\" rm -f {container}");
        }
    }

    private static string? InstalledWslc()
    {
        string path = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WSL", "wslc.exe")
            : "/mnt/c/Program Files/WSL/wslc.exe";
        return File.Exists(path) ? path : null;
    }

    private static void RequireMirroredNetworking()
    {
        (int status, string mode) = Proc.Capture("wslinfo", ["--networking-mode"], Proc.Quiet);
        if (status != 0 || mode.Trim() != "mirrored")
        {
            throw new NoAnswerException(
                "Docker is not running, and WSL containers need networkingMode=mirrored under [wsl2] in .wslconfig"
                + " (then wsl --shutdown). Or set the connection string variable named in SKILL.md.");
        }

        if (File.ReadAllText("/proc/sys/net/ipv4/tcp_tw_reuse").Trim() != "0")
        {
            Console.Error.WriteLine(
                "WSL reuses closed loopback ports early, which resets some SQL Server connections, so a replay may give no"
                + " answer. To avoid that until WSL restarts: sudo sysctl -w net.ipv4.tcp_tw_reuse=0");
        }
    }

    // A Windows program started from WSL sees only the variables WSLENV names.
    private ProcOptions Options(IReadOnlyDictionary<string, string> environment)
    {
        if (!_windowsProgramInWsl || environment.Count == 0)
        {
            return new() { Environment = environment };
        }

        string? shared = Environment.GetEnvironmentVariable("WSLENV");
        string names = string.Join(':', environment.Keys);
        return new()
        {
            Environment = new Dictionary<string, string>(environment)
            {
                ["WSLENV"] = string.IsNullOrEmpty(shared) ? names : $"{names}:{shared}",
            },
        };
    }

    [GeneratedRegex("\"HostPort\":\\s*\"([0-9]+)\"")]
    private static partial Regex HostPortPattern();
}
