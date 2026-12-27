using System;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace ExHyperV.Tools;

/// <summary>进程内执行原生 CPUID，读虚拟化相关位。仅 x64（ARM 无 CPUID 指令）。</summary>
internal static class CpuId
{
    public static bool Supported => RuntimeInformation.ProcessArchitecture == Architecture.X64;

    // CPUID.1:ECX[31]：本 OS 是否运行在 hypervisor 之上（来宾恒 true）。
    public static bool HypervisorPresent() => (Leaf(1)[2] & (1u << 31)) != 0;

    // 硬件虚拟化是否暴露给本 OS：Intel VMX(CPUID.1:ECX[5]) 或 AMD SVM(CPUID.80000001h:ECX[2])。
    public static bool HardwareVirtualizationExposed()
    {
        bool vmx = (Leaf(1)[2] & (1u << 5)) != 0;
        var ext = Leaf(0x80000000);
        bool svm = ext[0] >= 0x80000001 && (Leaf(0x80000001)[2] & (1u << 2)) != 0;
        return vmx || svm;
    }

    // CPU 厂商字符串（CPUID.0:EBX/EDX/ECX，例如 "GenuineIntel"、"AuthenticAMD"）。
    public static string VendorId()
    {
        var leaf = Leaf(0);
        return DecodeVendorId(leaf[1], leaf[3], leaf[2]);
    }

    internal static string DecodeVendorId(uint ebx, uint edx, uint ecx)
    {
        Span<char> chars = stackalloc char[12];
        WriteAscii(chars[0..4], ebx);
        WriteAscii(chars[4..8], edx);
        WriteAscii(chars[8..12], ecx);
        return new string(chars);

        static void WriteAscii(Span<char> dst, uint word)
        {
            dst[0] = (char)(word & 0xFF);
            dst[1] = (char)((word >> 8) & 0xFF);
            dst[2] = (char)((word >> 16) & 0xFF);
            dst[3] = (char)((word >> 24) & 0xFF);
        }
    }

    // 物理根分区独有 0x40000003:EBX[12]（总 bit 44，CpuManagement）。
    // 嵌套 L1 来宾也可持有 EBX[0]（总 bit 32，CreatePartitions）。
    public static bool IsHyperVRootPartition()
    {
        if (!HypervisorPresent()) return false;
        var v = Leaf(0x40000000);
        if (v[1] != 0x7263694D || v[2] != 0x666F736F || v[3] != 0x76482074) return false;   // "Microsoft Hv"
        return v[0] >= 0x40000003u && HasCpuManagement(Leaf(0x40000003)[1]);
    }

    internal static bool HasCpuManagement(uint featureEbx) => (featureEbx & 0x1000u) != 0;

    // Hyper-V 根分区 CPUID.40000006h:EAX[4] = DMA Remapping（hvix64 在 IOMMU 存在且启用 IOV 时置位）。
    public static bool IsHypervisorDmaRemappingAvailable()
    {
        if (!IsHyperVRootPartition()) return false;
        if (Leaf(0x40000000)[0] < 0x40000006u) return false;
        return (Leaf(0x40000006)[0] & 0x10u) != 0;
    }

    private static uint[] Leaf(uint leaf, uint subleaf = 0)
    {
        if (!Supported) throw new PlatformNotSupportedException(SR.Infra_CpuIdRequiresX64Process);
        var value = X86Base.CpuId(unchecked((int)leaf), unchecked((int)subleaf));
        return [unchecked((uint)value.Eax), unchecked((uint)value.Ebx), unchecked((uint)value.Ecx), unchecked((uint)value.Edx)];
    }
}
