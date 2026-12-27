using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>已分配 PCIe 设备的可查询字段，可按需选择。</summary>
public static class VmPcieDeviceFields
{
    /// <summary>PCIe 设备身份：已分配 PCIe 设备的宿主设备标识。</summary>
    /// <fielddoc>
    /// <meaning>已分配 PCIe 设备的宿主设备标识。</meaning>
    /// <source>PciExpressSettingData 与宿主 PCIe 设备身份清单，读取或派生 DeviceInstanceId。</source>
    /// <references><see cref="VmPcieService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<string> DeviceInstanceId = new("PcieDevice.DeviceInstanceId", nameof(SR.Query_PcieDevice_DeviceInstanceId), "PCIe", VmQueryCollection.PcieDevices, "PcieDevices", "DeviceInstanceId");

    /// <summary>PCIe 设备名称：已分配 PCIe 设备的显示名称。</summary>
    /// <fielddoc>
    /// <meaning>已分配 PCIe 设备的显示名称。</meaning>
    /// <source>PciExpressSettingData 与宿主 PCIe 设备身份清单，读取或派生 Name。</source>
    /// <references><see cref="VmPcieService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<string> Name = new("PcieDevice.Name", nameof(SR.Query_PcieDevice_Name), "PCIe", VmQueryCollection.PcieDevices, "PcieDevices", "Name");

    /// <summary>PCIe 设备类别：已分配 PCIe 设备的类别名称。</summary>
    /// <fielddoc>
    /// <meaning>已分配 PCIe 设备的类别名称。</meaning>
    /// <source>PciExpressSettingData 与宿主 PCIe 设备身份清单，读取或派生 ClassType。</source>
    /// <references><see cref="VmPcieService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<string> ClassType = new("PcieDevice.ClassType", nameof(SR.Query_PcieDevice_ClassType), "PCIe", VmQueryCollection.PcieDevices, "PcieDevices", "ClassType");

    /// <summary>PCIe 设备厂商：已分配 PCIe 设备的厂商名称。</summary>
    /// <fielddoc>
    /// <meaning>已分配 PCIe 设备的厂商名称。</meaning>
    /// <source>PciExpressSettingData 与宿主 PCIe 设备身份清单，读取或派生 Vendor。</source>
    /// <references><see cref="VmPcieService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<string> Vendor = new("PcieDevice.Vendor", nameof(SR.Query_PcieDevice_Vendor), "PCIe", VmQueryCollection.PcieDevices, "PcieDevices", "Vendor");

    /// <summary>PCIe 设备位置：已分配 PCIe 设备所引用的宿主资源路径。</summary>
    /// <fielddoc>
    /// <meaning>已分配 PCIe 设备所引用的宿主资源路径。</meaning>
    /// <unit>设备资源路径</unit>
    /// <source>PciExpressSettingData 与宿主 PCIe 设备身份清单，读取或派生 Path。</source>
    /// <references><see cref="VmPcieService"/>。</references>
    /// <modification kind="readonly" />
    /// </fielddoc>
    public static readonly VmQueryField<string> Path = new("PcieDevice.Path", nameof(SR.Query_PcieDevice_Path), "PCIe", VmQueryCollection.PcieDevices, "PcieDevices", "Path");

    internal static readonly VmQueryField[] Items = [DeviceInstanceId, Name, ClassType, Vendor, Path];
}
