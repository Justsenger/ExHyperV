using ExHyperV.Tools;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ExHyperV.Mcp.Hosting;

internal static class ProcessSignature
{
    internal static string Current { get; } = GetCurrent();

    private static string GetCurrent()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            return FormattableString.Invariant($"{Environment.ProcessId}:{current.StartTime.ToUniversalTime().Ticks}");
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("McpProcessStartTimeProbeFailed", TraceEventType.Verbose, error: ex);
            return Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        }
    }

    private const uint ProcessQueryLimitedInformation = 0x1000u;
    private const uint StillActive = 259u;
    private const int ErrorAccessDenied = 5;

    internal static bool IsAlive(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return false;
        string[] parts = content.Split(':', 2);
        if (!int.TryParse(parts[0], out int pid) || pid <= 0) return false;
        nint handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (handle == 0)
            return Marshal.GetLastWin32Error() == ErrorAccessDenied;

        try
        {
            if (GetExitCodeProcess(handle, out uint exitCode) && exitCode != StillActive)
                return false;
            if (parts.Length == 2 && long.TryParse(parts[1], out long expectedTicks))
            {
                if (!GetProcessTimes(handle, out long creationFileTime, out _, out _, out _))
                    return Marshal.GetLastWin32Error() == ErrorAccessDenied;
                return DateTime.FromFileTimeUtc(creationFileTime).Ticks == expectedTicks;
            }
            return true;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(nint hProcess, out uint lpExitCode);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(nint hProcess, out long lpCreationTime, out long lpExitTime, out long lpKernelTime, out long lpUserTime);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);
}
