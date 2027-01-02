using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ignixa.ImportFileRedeliveryReplay;

/// <summary>
/// Freezes, resumes and stops a process: POSIX signals, or their Windows equivalents. On Windows the process must have its
/// own process group and share this console, so Ctrl+Break reaches it alone; .NET's host stops on it as on SIGTERM.
/// </summary>
internal static partial class ProcessSignal
{
    private const uint CtrlBreakEvent = 1;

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

    internal static void Terminate(Process process)
    {
        if (OperatingSystem.IsWindows())
        {
            Check(GenerateConsoleCtrlEvent(CtrlBreakEvent, (uint)process.Id), "GenerateConsoleCtrlEvent");
            return;
        }

        Kill(process, "TERM");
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

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GenerateConsoleCtrlEvent(uint controlEvent, uint processGroupId);
}
