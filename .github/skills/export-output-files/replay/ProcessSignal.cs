using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ignixa.ExportOutputFilesReplay;

/// <summary>Freezes and resumes a process: SIGSTOP and SIGCONT, or their Windows equivalents.</summary>
internal static partial class ProcessSignal
{
    internal static void Freeze(Process process)
    {
        if (OperatingSystem.IsWindows())
        {
            Check(NtSuspendProcess(process.Handle) == 0, "NtSuspendProcess");
            return;
        }

        Kill(process, "STOP");
    }

    internal static void Resume(Process process)
    {
        if (OperatingSystem.IsWindows())
        {
            Check(NtResumeProcess(process.Handle) == 0, "NtResumeProcess");
            return;
        }

        Kill(process, "CONT");
    }

    private static void Kill(Process process, string name)
    {
        using var kill = Process.Start("kill", [$"-{name}", $"{process.Id}"]);
        kill.WaitForExit();
        Check(kill.ExitCode == 0, $"kill -{name}");
    }

    private static void Check(bool succeeded, string call)
    {
        if (!succeeded)
        {
            throw new InvalidOperationException($"{call} failed.");
        }
    }

    [LibraryImport("ntdll.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int NtSuspendProcess(nint process);

    [LibraryImport("ntdll.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int NtResumeProcess(nint process);
}
