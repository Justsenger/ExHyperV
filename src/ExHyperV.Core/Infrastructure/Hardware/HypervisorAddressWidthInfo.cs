using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ExHyperV.Tools;

// 直接向 Windows Hypervisor 查询宿主机物理地址位宽（PhysicalAddressWidth），免去启停虚拟机探测 MMIO 上限。
// 优先调用公开 API WinHvPlatform.dll!WHvGetCapability(WHvCapabilityCodePhysicalAddressWidth = 0x100A)；
// 老版本系统不支持 0x100A 时，回退到 WinHvPlatform.dll 与 vmwp.exe 同源的 vid.dll!VidGetPartitionProperty(-1, 0x00060006)。
internal static partial class HypervisorAddressWidthInfo
{
    private const int WhvCapabilityCodePhysicalAddressWidth = 0x0000100A; // WinHvPlatformDefs.h
    private const ulong HvPartitionPropertyPhysicalAddressWidth = 0x00060006UL;
    private static readonly nint InvalidPartitionHandle = -1;

    internal const uint MinValidPhysicalAddressWidth = 32;
    internal const uint MaxValidPhysicalAddressWidth = 52;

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

        // 宿主缓存仅保存物理上限，不能把某台虚拟机的 vmwp 限制带给其他虚拟机。
        return 1UL << (int)(physicalAddressWidth - 20);
    }

    // vmwp!MemoryManager::CreateGpaLayout 的页数上限。缺少代数或版本时用最低一档。
    internal static uint GetVmwpMaxGpaBits(Architecture arch, int hostBuild, int generation,
        Version? configVersion, bool allowGen1VmScaleUp = false)
    {
        if (configVersion is null || configVersion.Major < 8) return 40;
        if (generation == 1) return allowGen1VmScaleUp ? 42u : 40u;
        if (generation != 2) return 40;
        if (configVersion < new Version(9, 2)) return 44;
        return arch == Architecture.X64 && hostBuild >= 20348 ? 52u : 48u;
    }

    internal static bool IsValidPhysicalAddressWidth(ulong width) =>
        width is >= MinValidPhysicalAddressWidth and <= MaxValidPhysicalAddressWidth;

    private static uint? TryReadFromWhv(Func<(int Status, uint Written, uint Value)> whvQuery)
    {
        // ARM64 26100 已提供此能力。旧 x64 返回 WHV_E_UNKNOWN_CAPABILITY 时继续查 VID。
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
    [LibraryImport("WinHvPlatform.dll")]
    private static partial int WHvGetCapability(
        int capabilityCode,
        ref uint capabilityBuffer,
        uint capabilityBufferSizeInBytes,
        out uint writtenSizeInBytes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("vid.dll", SetLastError = true)]
    private static partial int VidGetPartitionProperty(
        nint partition,
        ulong propertyCode,
        out ulong propertyValue);
}
