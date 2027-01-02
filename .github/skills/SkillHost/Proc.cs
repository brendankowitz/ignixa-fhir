using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Ignixa.Skills;

/// <summary>Runs programs line by line into writers, so a log set by <see cref="Skill.Logged"/> receives their output too.</summary>
public static class Proc
{
    public static readonly ProcOptions Quiet = new() { Output = TextWriter.Null, Errors = TextWriter.Null };

    public static int Run(string program, IEnumerable<string> arguments, ProcOptions? options = null)
    {
        options ??= new();
        TextWriter output = options.Output ?? Console.Out;
        TextWriter errors = options.Errors ?? Console.Error;
        Lock gate = new();
        using Process process = Start(program, arguments, options);
        process.OutputDataReceived += (_, e) => Write(output, e.Data, gate);
        process.ErrorDataReceived += (_, e) => Write(errors, e.Data, gate);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        Feed(process, options.Input);
        process.WaitForExit();
        return process.ExitCode;
    }

    /// <summary>Runs a program and returns its standard output without carriage returns; its errors go to the usual writer.</summary>
    public static (int ExitCode, string Output) Capture(string program, IEnumerable<string> arguments, ProcOptions? options = null)
    {
        options ??= new();
        TextWriter errors = options.Errors ?? Console.Error;
        Lock gate = new();
        using Process process = Start(program, arguments, options);
        process.ErrorDataReceived += (_, e) => Write(errors, e.Data, gate);
        process.BeginErrorReadLine();
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Feed(process, options.Input);
        process.WaitForExit();
        return (process.ExitCode, output.GetAwaiter().GetResult().Replace("\r", string.Empty, StringComparison.Ordinal));
    }

    /// <summary>Returns the path of <paramref name="program"/> in a directory on PATH, or null.</summary>
    public static string? Which(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, program))
            .FirstOrDefault(CanStart);

    // As command -v decides: Docker Desktop leaves a dangling docker link in WSL while it is off, which File.Exists accepts.
    private static bool CanStart(string path)
    {
        FileInfo file = new(path);
        FileSystemInfo target = file.LinkTarget is null ? file : file.ResolveLinkTarget(returnFinalTarget: true) ?? file;
        const UnixFileMode Executable = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return target.Exists && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(target.FullName) & Executable) != 0);
    }

    private static Process Start(string program, IEnumerable<string> arguments, ProcOptions options)
    {
        if (Skill.Interrupted && !options.Cleanup)
        {
            throw new NoAnswerException("Interrupted.");
        }

        ProcessStartInfo info = new(program)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        if (options.WorkingDirectory is not null)
        {
            info.WorkingDirectory = options.WorkingDirectory;
        }

        foreach ((string name, string value) in options.Environment)
        {
            info.Environment[name] = value;
        }

        Process process = new() { StartInfo = info };
        try
        {
            process.Start();
            return process;
        }
        catch (Win32Exception e)
        {
            process.Dispose();
            throw new NoAnswerException($"Could not start {program}: {e.Message}", e);
        }
    }

    private static void Feed(Process process, ReadOnlyMemory<byte> input)
    {
        try
        {
            process.StandardInput.BaseStream.Write(input.Span);
            process.StandardInput.Close();
        }
        catch (IOException) when (process.HasExited)
        {
            // The program stopped reading; its exit code tells why.
        }
    }

    private static void Write(TextWriter writer, string? line, Lock gate)
    {
        if (line is null)
        {
            return;
        }

        lock (gate)
        {
            writer.WriteLine(line);
        }
    }
}
