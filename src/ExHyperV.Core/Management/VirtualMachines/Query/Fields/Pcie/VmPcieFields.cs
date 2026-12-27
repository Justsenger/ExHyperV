using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>虚拟机 PCIe 启动配置查询字段。</summary>
public static class VmPcieFields
{
    /// <summary>PCIe 启动支持：是否启用通过 PCI Express 设备启动的支持。</summary>
    /// <fielddoc>
    /// <meaning>是否启用通过 PCI Express 设备启动的支持。</meaning>
    /// <source>当前配置的 Msvm_VirtualSystemSettingData，读取或派生 BootPciExpress。</source>
    /// <applicability>ARM64 固件 26100.4202、28000.1 对小于 4 KiB 的有效 64 位内存 BAR 存在零页计算缺陷；28000.1450 样本已修正。设备启动还受 NVMe 类码、其他 BAR 条件及实际固件版本影响。</applicability>
    /// <verification>研究确认 ARM64 固件 26100.4202、28000.1 对小于 4 KiB 的有效 64 位内存 BAR 存在零页计算缺陷；28000.1450 样本修正此项，不等于所有 NVMe 均可启动。范围、其他 BAR 限制及证据见 <see cref="M:ExHyperV.Services.VmPcieService.SetBootPciExpressAsync(System.Guid,System.Boolean)"/>。</verification>
    /// <references><see cref="VmPcieService"/>。</references>
    /// <modification kind="supported" input="enabled" submission="单项提交"><see cref="M:ExHyperV.Services.VmPcieService.SetBootPciExpressAsync(System.Guid,System.Boolean)"/></modification>
    /// <values kind="options"><c>true</c>：启用 PCIe 启动；<c>false</c>：关闭。</values>
    /// </fielddoc>
    public static readonly VmQueryField<bool> BootPciExpress = new("Pcie.BootPciExpress", nameof(SR.Query_Pcie_BootPciExpress), "PCIe", VmQueryCollection.VirtualMachine, "Settings", "BootPciExpress");

    internal static readonly VmQueryField[] Items = [BootPciExpress];
}
