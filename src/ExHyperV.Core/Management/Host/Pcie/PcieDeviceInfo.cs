namespace ExHyperV.Models
{
    /// <summary>宿主机当前在位观测到的复合 PCIe 非 PCI 硬件子设备摘要。</summary>
    public sealed class PcieIncludedDevice
    {
        /// <summary>子设备的显示名称。</summary>
        /// <fielddoc>
        /// <meaning>子设备的显示名称。</meaning>
        /// </fielddoc>
        public string Name { get; init; } = string.Empty;

        /// <summary>子设备的原始 PnP 设备类别名称。</summary>
        /// <fielddoc>
        /// <meaning>子设备的原始 PnP 设备类别名称。</meaning>
        /// <values kind="format">设备类别文本，例如 Net、USB、Bluetooth、Media。</values>
        /// </fielddoc>
        public string ClassType { get; init; } = string.Empty;

        // Media also covers non-audio devices. Only use the driver name to disambiguate that class.
        internal static bool IsAudio(string classType, string name) => classType.Trim().ToUpperInvariant() switch
        {
            "SOUND" or "AUDIOENDPOINT" => true,
            "MEDIA" => name.Contains("audio", StringComparison.OrdinalIgnoreCase)
                || name.Contains("音频", StringComparison.Ordinal),
            _ => false
        };
    }

    /// <summary>具有 DDA 位置路径的 PCIe 设备及其当前归属。</summary>
    public partial class PcieDeviceInfo
    {
        /// <summary>PCIe 设备的友好名称。</summary>
        /// <fielddoc>
        /// <meaning>PCIe 设备的友好名称。</meaning>
        /// </fielddoc>
        public string FriendlyName { get; init; } = string.Empty;
        /// <summary>Windows 驱动提供的 PnP 设备类别，用于设备类型判断。</summary>
        /// <fielddoc>
        /// <meaning>Windows 驱动提供的 PnP 设备类别，用于设备类型判断。</meaning>
        /// <values kind="format">设备类别文本，例如 Display、Net、USB。</values>
        /// </fielddoc>
        public string ClassType { get; init; } = string.Empty;
        /// <summary>用于显示的设备类别文本，与 ClassType 保持简洁对应。</summary>
        /// <fielddoc>
        /// <meaning>用于显示的设备类别文本，复合设备的硬件子项改由 IncludedDevices 列表提供。</meaning>
        /// </fielddoc>
        public string DisplayClassType { get; init; } = string.Empty;
        /// <summary>宿主机当前在位观测到的主要非 PCI 硬件子设备，已过滤软件节点与外设边界，设备卸除或分配后不可观测时为空。</summary>
        /// <fielddoc>
        /// <meaning>宿主机当前在位观测到的主要非 PCI 硬件子设备，已过滤软件节点与外设边界，设备卸除或分配后不可观测时为空。</meaning>
        /// </fielddoc>
        public IReadOnlyList<PcieIncludedDevice> IncludedDevices { get; init; } = [];
        /// <summary>PCIe 设备的 PnP 实例标识，用于核对设备身份。</summary>
        /// <fielddoc>
        /// <meaning>PCIe 设备的 PnP 实例标识，用于核对设备身份。</meaning>
        /// </fielddoc>
        public string InstanceId { get; init; } = string.Empty;
        /// <summary>DDA 分配使用的 PCIe 位置路径。操作时与同次查询的 InstanceId 一起传入，以匹配位置上的设备。</summary>
        /// <fielddoc>
        /// <meaning>DDA 分配使用的 PCIe 位置路径。操作时与同次查询的 InstanceId 一起传入，以匹配位置上的设备。</meaning>
        /// </fielddoc>
        public string Path { get; init; } = string.Empty;
        /// <summary>PCIe 设备制造商名称。</summary>
        /// <fielddoc>
        /// <meaning>PCIe 设备制造商名称。</meaning>
        /// </fielddoc>
        public string Vendor { get; init; } = string.Empty;

        /// <summary>设备当前归属的宿主、虚拟机或未分配状态。实际转移通过 PCIe 管理服务执行。</summary>
        public PcieAssignmentTarget Assignment { get; set; } = PcieAssignmentTarget.Unassigned;
    }
}
