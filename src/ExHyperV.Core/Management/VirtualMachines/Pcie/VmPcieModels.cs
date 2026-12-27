namespace ExHyperV.Models;

/// <summary>虚拟机 PCIe 启动设置及已分配设备的查询结果。</summary>
public sealed class VmPcieSettings
{
    /// <summary>宿主是否提供 BootPciExpress 属性。</summary>
    public bool BootPciExpressAvailable { get; init; }
    /// <summary>是否配置启用启动阶段 vPCI。固件与设备限制见 VmPcieService.SetBootPciExpressAsync。</summary>
    public bool BootPciExpress { get; init; }
    /// <summary>已分配 PCIe 设备设置的可变列表。</summary>
    public List<VmPcieDeviceSetting> Devices { get; init; } = [];
}

/// <summary>单个已分配 PCIe 设备的身份和硬件信息。</summary>
public class VmPcieDeviceSetting
{
    /// <summary>设备的显示名称。</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>设备 PnP 类别。</summary>
    public string ClassType { get; init; } = string.Empty;
    /// <summary>宿主 PnP 设备实例 ID。</summary>
    public string DeviceInstanceId { get; init; } = string.Empty;
    /// <summary>宿主 PCIe 设备位置路径。</summary>
    public string Path { get; init; } = string.Empty;
    /// <summary>设备制造商的显示名称。</summary>
    public string Vendor { get; init; } = string.Empty;
    /// <summary>宿主机当前在位观测到的主要非 PCI 硬件子设备，设备卸除或分配后不可观测时为空。</summary>
    public IReadOnlyList<PcieIncludedDevice> IncludedDevices { get; init; } = [];
}
