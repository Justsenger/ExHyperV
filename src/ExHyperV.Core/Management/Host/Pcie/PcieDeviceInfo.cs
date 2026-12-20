namespace ExHyperV.Models
{
    /// <summary>PCIe 设备无法通过 Hyper-V 硬件直通门禁的硬性限制原因。</summary>
    public enum PcieHardwareRestriction
    {
        /// <summary>所属 PCIe 根总线未获得 ACPI 原生控制权。</summary>
        NoNativePciExpressControl = 1,
        /// <summary>设备依赖主板固件划定的保留内存（RMRR）。</summary>
        RequiresReservedMemoryRegion = 2,
        /// <summary>设备为传统 PCI 或非标准 PCIe 端点，缺少标准 PCIe 能力结构。</summary>
        NotPciExpress = 3,
        /// <summary>设备仅支持传统线中断（INTx），不支持 MSI 或 MSI-X 消息中断。</summary>
        NoMessageSignaledInterrupt = 4,
        /// <summary>宿主机未开启硬件 IOMMU（Intel VT-d / AMD-Vi）。</summary>
        HostIovUnsupported = 5,
        /// <summary>宿主机缺少直通驱动 pcip.sys 或服务注册。</summary>
        PcipDriverMissing = 6,
        /// <summary>宿主机系统不允许停用该设备，不能从宿主机卸下。</summary>
        NotDisableable = 7,
    }

    /// <summary>PCIe 设备的已知硬件复位缺陷类别，仅用于非拦截提示。</summary>
    public enum PcieResetQuirk
    {
        /// <summary>无已知硬件复位缺陷。</summary>
        None = 0,
        /// <summary>AMD Polaris / Vega / Navi 1x 已知 Reset Bug。</summary>
        AmdResetBug = 1,
        /// <summary>已知假 FLR 或 SBR 后掉线缺陷。</summary>
        BrokenReset = 2,
    }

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

        /// <summary>设备不满足的 Hyper-V PCIe 直通硬性硬件限制集合；为空表示当前已检测项全部通过。</summary>
        /// <fielddoc>
        /// <meaning>设备不满足的 Hyper-V PCIe 直通硬性硬件限制集合；为空表示当前已检测项全部通过。</meaning>
        /// </fielddoc>
        public IReadOnlyList<PcieHardwareRestriction> HardwareRestrictions { get; init; } = [];

        /// <summary>显示设备是否位于宿主机主显示输出引导路径（DEVPKEY_PciDevice_OnPostPath）。</summary>
        /// <fielddoc>
        /// <meaning>显示设备是否位于宿主机主显示输出引导路径。</meaning>
        /// </fielddoc>
        public bool OnPostPath { get; init; }

        /// <summary>设备命中的已知硬件复位缺陷类别，用于选择器非拦截提示。</summary>
        /// <fielddoc>
        /// <meaning>设备命中的已知硬件复位缺陷类别。</meaning>
        /// </fielddoc>
        public PcieResetQuirk ResetQuirk { get; init; }
    }
}
