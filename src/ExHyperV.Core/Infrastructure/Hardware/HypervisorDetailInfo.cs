using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace ExHyperV.Tools;

internal enum HypervisorPartitionRole
{
    NoHypervisor,
    HyperVRoot,
    NestedL1Guest,
    GuestOrOtherHypervisor
}

internal readonly record struct HypervisorDetail(
    HypervisorPartitionRole Role, ulong HvFeatures, uint HwFeatures, Architecture Architecture)
{
    internal bool DmaRemapping => (HwFeatures & (Architecture == Architecture.Arm64 ? 0x04u : 0x10u)) != 0;
    internal bool InterruptRemapping => (HwFeatures & (Architecture == Architecture.Arm64 ? 0x08u : 0x20u)) != 0;
}

// ntoskrnl!HvlQueryDetailInfo 返回七个 16 字节叶。查询失败与成功返回空厂商的含义不同。
internal static partial class HypervisorDetailInfo
{
    private const int SystemHypervisorDetailInformation = 0x9F;
    private const int DetailSize = 0x70;
    private const ulong CpuManagement = 1UL << 44;
    private const ulong CreatePartitions = 1UL << 32;

    internal static unsafe HypervisorDetail? TryRead()
    {
        Span<byte> buffer = stackalloc byte[DetailSize];
        buffer.Clear();
        try
        {
            fixed (byte* ptr = buffer)
            {
                int status = NtQuerySystemInformation(SystemHypervisorDetailInformation, ptr, DetailSize, out uint returned);
                return ParseQueryResult(status, returned, buffer, RuntimeInformation.OSArchitecture);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            CoreDiagnostics.Report("PlatformQueryUnavailable", error: ex);
            return null;
        }
    }

    internal static HypervisorDetail? ParseQueryResult(int status, uint returned, ReadOnlySpan<byte> buffer, Architecture arch)
        => status >= 0 && returned == DetailSize && TryParse(buffer, arch, out var detail) ? detail : null;

    internal static bool TryParse(ReadOnlySpan<byte> buffer, Architecture arch, out HypervisorDetail detail)
    {
        detail = default;
        if (buffer.Length != DetailSize || arch is not (Architecture.X64 or Architecture.Arm64))
            return false;

        // x64 的 EAX 是最大功能号，ARM64 的 HviGetHypervisorVendorAndMaxFunction 清零后执行 stur x8, [x0, #0x4]。
        var vendor = buffer[4..16];
        bool microsoft = arch == Architecture.Arm64
            ? BinaryPrimitives.ReadUInt64LittleEndian(buffer[4..12]) == 0x567265707948734DUL // MsHyperV
                && !buffer[12..16].ContainsAnyExcept((byte)0)
            : vendor.SequenceEqual("Microsoft Hv"u8);
        ulong features = BinaryPrimitives.ReadUInt64LittleEndian(buffer[0x30..]);
        uint hardware = BinaryPrimitives.ReadUInt32LittleEndian(buffer[0x40..]);
        var role = !vendor.ContainsAnyExcept((byte)0) ? HypervisorPartitionRole.NoHypervisor
            : !microsoft ? HypervisorPartitionRole.GuestOrOtherHypervisor
            : (features & CpuManagement) != 0 ? HypervisorPartitionRole.HyperVRoot
            : (features & CreatePartitions) != 0 ? HypervisorPartitionRole.NestedL1Guest
            : HypervisorPartitionRole.GuestOrOtherHypervisor;
        detail = new(role, features, hardware, arch);
        return true;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQuerySystemInformation(int informationClass,
        byte* information, uint length, out uint returnedLength);
}
