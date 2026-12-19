using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ExHyperV.Tools;

// SystemHypervisorInformation 的用户态查询自 Windows Build 20348 起放开；19045 及以前内核硬拒绝用户态（0xC0000022）。
internal static class HypervisorSchedulerInfo
{
    internal static (bool Succeeded, bool Present, byte Scheduler) Read()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348)) return (false, false, 0);
        try
        {
            int status = NtQuerySystemInformation(91, out HypervisorInformation info, 16, out uint returned);
            if (status < 0 || returned != 16 || info.Connected > 1 || info.DebuggingEnabled > 1 || info.Present > 1)
                return (false, false, 0);
            return (true, info.Present == 1, info.Scheduler);
        }
        catch (Exception error)
        {
            CoreDiagnostics.Report("KernelSchedulerQueryFailed", error: error);
            return (false, false, 0);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HypervisorInformation
    {
        public byte Connected;
        public byte DebuggingEnabled;
        public byte Present;
        public byte Scheduler;
        public uint Padding;
        public ulong EnabledEnlightenments;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQuerySystemInformation(int informationClass,
        out HypervisorInformation information, uint length, out uint returnedLength);
}
