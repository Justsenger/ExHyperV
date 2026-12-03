using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ExHyperV.Tools;

// 直接向 Windows Hypervisor 查询宿主机物理地址位宽（PhysicalAddressWidth），免去启停虚拟机探测 MMIO 上限。
// 优先调用公开 API WinHvPlatform.dll!WHvGetCapability(WHvCapabilityCodePhysicalAddressWidth = 0x100A)；
// 老版本系统不支持 0x100A 时，回退到 WinHvPlatform.dll 与 vmwp.exe 同源的 vid.dll!VidGetPartitionProperty(-1, 0x00060006)。
internal static class HypervisorAddressWidthInfo
{
    private const int WhvCapabilityCodePhysicalAddressWidth = 0x0000100A;
    private const ulong HvPartitionPropertyPhysicalAddressWidth = 0x00060006UL;
    private static readonly nint InvalidPartitionHandle = -1;

    internal const uint MinValidPhysicalAddressWidth = 32;
    internal const uint MaxValidPhysicalAddressWidth = 52;
    internal const uint MaxVmwpGpaAddressWidth = 48;

    internal static uint? ReadPhysicalAddressWidth() => ReadPhysicalAddressWidth(QueryWhv, QueryVid);

    internal static uint? ReadPhysicalAddressWidth(
        Func<(int Status, uint Written, uint Value)> whvQuery,
        Func<(bool Ok, ulong Value)> vidQuery)
    {
        if (TryReadFromWhv(whvQuery) is uint whvWidth)
            return whvWidth;

        return TryReadFromVid(vidQuery);
    }

    internal static ulong? ToHostMmioCeilingMiB(uint physicalAddressWidth)
    {
        if (!IsValidPhysicalAddressWidth(physicalAddressWidth))
            return null;

        // vmwp.exe 对现代 Gen 2（>= 9.2）虚拟机的 GPA 空间硬封顶为 48 位（256 TiB = 268435456 MiB）。
        uint clampedWidth = Math.Min(physicalAddressWidth, MaxVmwpGpaAddressWidth);
        return 1UL << (int)(clampedWidth - 20);
    }

    internal static bool IsValidPhysicalAddressWidth(ulong width) =>
        width is >= MinValidPhysicalAddressWidth and <= MaxValidPhysicalAddressWidth;

    private static uint? TryReadFromWhv(Func<(int Status, uint Written, uint Value)> whvQuery)
    {
        if (RuntimeInformation.OSArchitecture == Architecture.Arm64 &&
            !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100, 3915))
            return null;

        try
        {
            var result = whvQuery();
            if (result.Status == 0 && result.Written == sizeof(uint) && IsValidPhysicalAddressWidth(result.Value))
                return result.Value;
        }
        catch (Exception error)
        {
            CoreDiagnostics.Report("HostAddressWidthWhvQueryUnavailable", TraceEventType.Verbose, error: error);
        }

        return null;
    }

    private static uint? TryReadFromVid(Func<(bool Ok, ulong Value)> vidQuery)
    {
        try
        {
            var result = vidQuery();
            if (result.Ok && IsValidPhysicalAddressWidth(result.Value))
                return (uint)result.Value;
        }
        catch (Exception error)
        {
            CoreDiagnostics.Report("HostAddressWidthVidQueryUnavailable", TraceEventType.Verbose, error: error);
        }

        return null;
    }

    private static (int Status, uint Written, uint Value) QueryWhv()
    {
        uint value = 0;
        int status = WHvGetCapability(WhvCapabilityCodePhysicalAddressWidth, ref value, sizeof(uint), out uint written);
        return (status, written, value);
    }

    private static (bool Ok, ulong Value) QueryVid()
    {
        bool ok = VidGetPartitionProperty(InvalidPartitionHandle, HvPartitionPropertyPhysicalAddressWidth, out ulong value) != 0;
        return (ok, value);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("WinHvPlatform.dll", ExactSpelling = true)]
    private static extern int WHvGetCapability(
        int capabilityCode,
        ref uint capabilityBuffer,
        uint capabilityBufferSizeInBytes,
        out uint writtenSizeInBytes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("vid.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int VidGetPartitionProperty(
        nint partition,
        ulong propertyCode,
        out ulong propertyValue);
}
