using System.Runtime.InteropServices;

namespace ExHyperV.Tools;

internal readonly partial record struct VmPerfControlSupportInfo(
    int Build, bool Present, byte Scheduler, bool? SelectionSupported)
{
    internal bool SupportsHints => Build >= 28000 && SupportsLegacyControl;
    internal bool SupportsCap => Build >= 28000 ? Present && SelectionSupported != false : SupportsLegacyControl;
    private bool SupportsLegacyControl => Present && Scheduler is 1 or 3 && SelectionSupported != false;

    internal static VmPerfControlSupportInfo Read(int build)
    {
        var scheduler = HypervisorSchedulerInfo.Read();
        return new(build, scheduler.Succeeded && scheduler.Present, scheduler.Scheduler, ReadSelectionSupport());
    }

    internal static bool? DecodeSelectionSupport(int status, byte supported)
        => status < 0 ? null : supported != 0;

    private static unsafe bool? ReadSelectionSupport()
    {
        try
        {
            ulong query = 0x45;
            byte* result = stackalloc byte[20];
            result[0] = 0;
            int status = NtPowerInformation(0x57, ref query, sizeof(ulong), result, 20);
            return DecodeSelectionSupport(status, result[0]);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null;
        }
    }

    internal static bool AllowsDynamicCpuClusterCompatibility()
    {
        try
        {
            int hr = SLGetWindowsInformationDWORD("Microsoft-Windows-Hyper-V-AllowDynamicCpuClusterCompatibility", out uint value);
            return hr >= 0 && value != 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtPowerInformation(int informationLevel, ref ulong inputBuffer,
        uint inputBufferLength, byte* outputBuffer, uint outputBufferLength);

    [LibraryImport("slc.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SLGetWindowsInformationDWORD(string valueName, out uint value);
}
