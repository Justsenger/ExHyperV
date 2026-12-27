using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ExHyperV.Tools;

namespace ExHyperV.Services;

internal enum HostIommuReason
{
    Ready,
    NotPresentOrDisabledInFirmware,
    DisabledByPolicy,
    InterruptRemappingUnsupported,
    DmaRemappingUnsupported,
    FirmwareTableError,
    DisabledByErrata,
    GuestPartition,
    RuntimeUnavailable
}

internal enum HostIommuProbeSource
{
    None,
    VidHypervisor,
    AcpiFirmwareTable,
    HypervisorDetail,
    CpuId
}

internal readonly record struct HostIommuStatus(
    bool Available,
    HostIommuReason Reason,
    HostIommuProbeSource Source);

// 白盒对齐 hvloader.dll + hvix64.exe + vmms.exe 的硬件 IOMMU / SMMU 探测：
// 路径 1：Hyper-V 根分区运行时通过 vid.dll!VidGetSystemInformation(h, 0, ...) 读取 48 字节内核态结论（与 vmms.exe!VmIovStatusManager::SetIommuErrors 同源）。
// 根分区无权读取 VID 时只看内核硬件特性。仅确认没有监控程序时读取 ACPI DMAR / IVRS / IORT。
internal static partial class HostIommuProbe
{
    private const uint AcpiFirmwareTableProvider = 0x41435049u; // 'ACPI'
    private const uint AcpiTableDmar = 0x52414D44u; // "DMAR" (LE)
    private const uint AcpiTableIvrs = 0x53525649u; // "IVRS" (LE)
    private const uint AcpiTableIort = 0x54524F49u; // "IORT" (LE)
    private const uint VidSystemInfoIommuStatus = 0u;
    private const int VidIommuStatusSize = 48;
    private const int AcpiTableHeaderMinSize = 48;
    private const int MaxAcpiTableBytes = 4 * 1024 * 1024;

    internal static HostIommuStatus Probe()
    {
        var detail = HypervisorDetailInfo.TryRead();
        return Probe(detail, () => HypervisorPlatformInfo.ReadRole(null), TryProbeViaVid,
            () => ProbeViaAcpi(RuntimeInformation.OSArchitecture, ReadX64CpuVendor, ReadAcpiFirmwareTable));
    }

    internal static HostIommuStatus Probe(HypervisorDetail? detail, Func<HypervisorPartitionRole?> fallbackRole,
        Func<HostIommuStatus?> probeVid, Func<HostIommuStatus> probeAcpi)
    {
        var role = detail?.Role ?? fallbackRole();
        if (IsGuestPartition(role))
            return new(false, HostIommuReason.GuestPartition,
                detail.HasValue ? HostIommuProbeSource.HypervisorDetail : HostIommuProbeSource.CpuId);
        if (role == HypervisorPartitionRole.NoHypervisor)
            return probeAcpi();

        if (role == HypervisorPartitionRole.HyperVRoot)
        {
            if (probeVid() is { } status) return status;
            if (detail is { } root)
            {
                var reason = !root.InterruptRemapping ? HostIommuReason.InterruptRemappingUnsupported
                    : !root.DmaRemapping ? HostIommuReason.DmaRemappingUnsupported : HostIommuReason.Ready;
                return new(reason == HostIommuReason.Ready, reason, HostIommuProbeSource.HypervisorDetail);
            }
        }
        return new(false, HostIommuReason.RuntimeUnavailable, HostIommuProbeSource.None);
    }

    private static bool IsGuestPartition(HypervisorPartitionRole? role)
        => role is HypervisorPartitionRole.GuestOrOtherHypervisor or HypervisorPartitionRole.NestedL1Guest;

    internal static HostIommuStatus? ParseVidIommuStatus(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < VidIommuStatusSize)
            return null;

        // 严格对齐 vmms.exe!VmIovStatusManager::SetIommuErrors（x64 与 ARM64 偏移一致）：
        // +0x00: Present (byte)
        // +0x08: Policy (int64, 2 = DisabledByPolicy / hypervisoriommupolicy)
        // +0x18: CapabilityFlags (bit 1 = 缺中断重映射, bit 3 = 缺 DMA 重映射)
        // +0x20: ErrorFlags (bits 0..62 = 固件表错误, bit 63 / <0 = 勘误禁用)
        if (buffer[0x00] == 0)
            return new(false, HostIommuReason.NotPresentOrDisabledInFirmware, HostIommuProbeSource.VidHypervisor);

        if (BinaryPrimitives.ReadInt64LittleEndian(buffer.Slice(0x08, 8)) == 2)
            return new(false, HostIommuReason.DisabledByPolicy, HostIommuProbeSource.VidHypervisor);

        byte capFlags = buffer[0x18];
        if ((capFlags & 0x02) != 0)
            return new(false, HostIommuReason.InterruptRemappingUnsupported, HostIommuProbeSource.VidHypervisor);
        if ((capFlags & 0x08) != 0)
            return new(false, HostIommuReason.DmaRemappingUnsupported, HostIommuProbeSource.VidHypervisor);

        long errorFlags = BinaryPrimitives.ReadInt64LittleEndian(buffer.Slice(0x20, 8));
        if (((ulong)errorFlags & 0x7FFF_FFFF_FFFF_FFFFUL) != 0)
            return new(false, HostIommuReason.FirmwareTableError, HostIommuProbeSource.VidHypervisor);
        if (errorFlags < 0)
            return new(false, HostIommuReason.DisabledByErrata, HostIommuProbeSource.VidHypervisor);

        return new(true, HostIommuReason.Ready, HostIommuProbeSource.VidHypervisor);
    }

    internal static HostIommuStatus ParseDmarTable(ReadOnlySpan<byte> table)
    {
        if (table.Length < AcpiTableHeaderMinSize ||
            BinaryPrimitives.ReadUInt32LittleEndian(table[0..4]) != AcpiTableDmar)
            return new(false, HostIommuReason.NotPresentOrDisabledInFirmware, HostIommuProbeSource.AcpiFirmwareTable);

        // 对齐 hvloader.dll!BtpProcessIntelIommu：DMAR 偏移 0x25 的 Flags bit 0 表示中断重映射能力。
        if ((table[0x25] & 0x01) == 0)
            return new(false, HostIommuReason.InterruptRemappingUnsupported, HostIommuProbeSource.AcpiFirmwareTable);

        return new(true, HostIommuReason.Ready, HostIommuProbeSource.AcpiFirmwareTable);
    }

    internal static HostIommuStatus ParseIvrsTable(ReadOnlySpan<byte> table)
    {
        if (table.Length < AcpiTableHeaderMinSize ||
            BinaryPrimitives.ReadUInt32LittleEndian(table[0..4]) != AcpiTableIvrs)
            return new(false, HostIommuReason.NotPresentOrDisabledInFirmware, HostIommuProbeSource.AcpiFirmwareTable);

        return new(true, HostIommuReason.Ready, HostIommuProbeSource.AcpiFirmwareTable);
    }

    internal static HostIommuStatus ParseIortTable(ReadOnlySpan<byte> table)
    {
        if (table.Length < AcpiTableHeaderMinSize ||
            BinaryPrimitives.ReadUInt32LittleEndian(table[0..4]) != AcpiTableIort)
            return new(false, HostIommuReason.NotPresentOrDisabledInFirmware, HostIommuProbeSource.AcpiFirmwareTable);

        uint nodeCount = BinaryPrimitives.ReadUInt32LittleEndian(table.Slice(0x24, 4));
        uint nodeOffset = BinaryPrimitives.ReadUInt32LittleEndian(table.Slice(0x28, 4));
        if (nodeCount == 0 || nodeOffset < AcpiTableHeaderMinSize || nodeOffset >= (uint)table.Length)
            return new(false, HostIommuReason.NotPresentOrDisabledInFirmware, HostIommuProbeSource.AcpiFirmwareTable);

        long offset = nodeOffset;
        for (uint i = 0; i < nodeCount; i++)
        {
            if (offset + 3 > table.Length)
                break;

            byte nodeType = table[(int)offset];
            ushort nodeLength = BinaryPrimitives.ReadUInt16LittleEndian(table.Slice((int)offset + 1, 2));
            if (nodeLength < 3 || offset + nodeLength > table.Length)
                break;

            // ACPI IORT 规范：Type 3 = SMMUv1/SMMUv2，Type 4 = SMMUv3。
            if (nodeType is 3 or 4)
                return new(true, HostIommuReason.Ready, HostIommuProbeSource.AcpiFirmwareTable);

            offset += nodeLength;
        }

        return new(false, HostIommuReason.NotPresentOrDisabledInFirmware, HostIommuProbeSource.AcpiFirmwareTable);
    }

    internal static HostIommuStatus ProbeViaAcpi(
        Architecture architecture,
        Func<string> readCpuVendor,
        Func<uint, byte[]?> readAcpiTable)
    {
        if (architecture == Architecture.Arm64)
        {
            byte[]? iort = readAcpiTable(AcpiTableIort);
            return iort is null
                ? new(false, HostIommuReason.NotPresentOrDisabledInFirmware, HostIommuProbeSource.AcpiFirmwareTable)
                : ParseIortTable(iort);
        }

        if (architecture == Architecture.X64)
        {
            string vendor = readCpuVendor();
            if (string.Equals(vendor, "GenuineIntel", StringComparison.Ordinal))
            {
                byte[]? dmar = readAcpiTable(AcpiTableDmar);
                return dmar is null
                    ? new(false, HostIommuReason.NotPresentOrDisabledInFirmware, HostIommuProbeSource.AcpiFirmwareTable)
                    : ParseDmarTable(dmar);
            }

            if (string.Equals(vendor, "AuthenticAMD", StringComparison.Ordinal))
            {
                byte[]? ivrs = readAcpiTable(AcpiTableIvrs);
                return ivrs is null
                    ? new(false, HostIommuReason.NotPresentOrDisabledInFirmware, HostIommuProbeSource.AcpiFirmwareTable)
                    : ParseIvrsTable(ivrs);
            }

            byte[]? fallbackDmar = readAcpiTable(AcpiTableDmar);
            if (fallbackDmar is not null)
                return ParseDmarTable(fallbackDmar);

            byte[]? fallbackIvrs = readAcpiTable(AcpiTableIvrs);
            if (fallbackIvrs is not null)
                return ParseIvrsTable(fallbackIvrs);
        }

        return new(false, HostIommuReason.NotPresentOrDisabledInFirmware, HostIommuProbeSource.AcpiFirmwareTable);
    }

    private static unsafe HostIommuStatus? TryProbeViaVid()
    {
        nint handle = 0;
        try
        {
            handle = VidOpenStatisticsHandle();
            if (handle == 0 || handle == -1)
                return null;

            Span<byte> buffer = stackalloc byte[VidIommuStatusSize];
            buffer.Clear();
            uint bytesReturned = 0;
            int ok;
            fixed (byte* ptr = buffer)
            {
                ok = VidGetSystemInformation(
                    handle,
                    VidSystemInfoIommuStatus,
                    0,
                    0,
                    ptr,
                    VidIommuStatusSize,
                    out bytesReturned);
            }

            if (ok == 0 || bytesReturned != VidIommuStatusSize)
                return null;

            return ParseVidIommuStatus(buffer);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null;
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("IommuProbeFailed", TraceEventType.Verbose, error: ex);
            return null;
        }
        finally
        {
            if (handle != 0 && handle != -1)
            {
                try { VidCloseStatisticsHandle(handle); }
                catch (Exception ex) { CoreDiagnostics.Report("IommuProbeFailed", TraceEventType.Verbose, error: ex); }
            }
        }
    }

    private static string ReadX64CpuVendor()
    {
        if (!CpuId.Supported)
            return string.Empty;
        try
        {
            return CpuId.VendorId();
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("IommuProbeFailed", TraceEventType.Verbose, error: ex);
            return string.Empty;
        }
    }

    private static unsafe byte[]? ReadAcpiFirmwareTable(uint tableSignature)
    {
        try
        {
            uint required = GetSystemFirmwareTable(AcpiFirmwareTableProvider, tableSignature, null, 0);
            if (required < AcpiTableHeaderMinSize || required > MaxAcpiTableBytes)
                return null;

            byte[] buffer = new byte[required];
            fixed (byte* ptr = buffer)
            {
                uint written = GetSystemFirmwareTable(AcpiFirmwareTableProvider, tableSignature, ptr, required);
                if (written < AcpiTableHeaderMinSize || written > required)
                    return null;
                return written == required ? buffer : buffer.AsSpan(0, (int)written).ToArray();
            }
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("IommuProbeFailed", TraceEventType.Verbose, error: ex);
            return null;
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("vid.dll", SetLastError = true)]
    private static partial nint VidOpenStatisticsHandle();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("vid.dll", SetLastError = true)]
    private static unsafe partial int VidGetSystemInformation(
        nint statisticsHandle,
        uint informationClass,
        nint inputBuffer,
        uint inputBufferSize,
        byte* outputBuffer,
        uint outputBufferSize,
        out uint bytesReturned);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("vid.dll", SetLastError = true)]
    private static partial int VidCloseStatisticsHandle(nint statisticsHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial uint GetSystemFirmwareTable(
        uint firmwareTableProviderSignature,
        uint firmwareTableID,
        byte* firmwareTableBuffer,
        uint bufferSize);
}
