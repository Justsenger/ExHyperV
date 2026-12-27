using System.Runtime.InteropServices;

namespace ExHyperV.Tools;

internal static partial class HypervisorPlatformInfo
{
    // 宿主诊断和调度器只认物理根分区。嵌套 L1 的分区创建权只用于判断虚拟化能力。
    internal static bool? IsRootPartition() => IsRootPartition(ReadRole(HypervisorDetailInfo.TryRead()));

    internal static bool? IsRootPartition(HypervisorPartitionRole? role)
        => role.HasValue ? role == HypervisorPartitionRole.HyperVRoot : null;

    internal static HypervisorPartitionRole? ReadRole(HypervisorDetail? detail)
        => ReadRole(detail, RuntimeInformation.OSArchitecture, CpuId.Supported,
            CpuId.HypervisorPresent, CpuId.IsHyperVRootPartition);

    internal static HypervisorPartitionRole? ReadRole(HypervisorDetail? detail, Architecture arch,
        bool cpuIdSupported, Func<bool> present, Func<bool> isRoot)
    {
        if (detail.HasValue) return detail.Value.Role;
        if (arch != Architecture.X64 || !cpuIdSupported) return null;
        if (!present()) return HypervisorPartitionRole.NoHypervisor;
        return isRoot() ? HypervisorPartitionRole.HyperVRoot : HypervisorPartitionRole.GuestOrOtherHypervisor;
    }

    // winnt.h PF_VIRT_FIRMWARE_ENABLED
    internal static bool FirmwareVirtualizationEnabled() => IsProcessorFeaturePresent(0x15) != 0;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial int IsProcessorFeaturePresent(uint processorFeature);
}
