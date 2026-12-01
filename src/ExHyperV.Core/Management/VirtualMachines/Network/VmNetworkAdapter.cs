using ExHyperV.Services;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;

namespace ExHyperV.Models
{

    // WMI: Msvm_EthernetSwitchPortVlanSettingData.OperationMode
    /// <summary>虚拟交换机端口的 VLAN 工作模式，对应 Hyper-V OperationMode。</summary>
    public enum VlanOperationMode
    {
        /// <summary>尚未指定或识别模式。</summary>
        Unknown = 0,
        /// <summary>接入模式，端口使用单个接入 VLAN。</summary>
        Access = 1,
        /// <summary>中继模式，使用本征 VLAN 和允许 VLAN 列表。</summary>
        Trunk = 2,
        /// <summary>专用 VLAN 模式。</summary>
        Private = 3,
        /// <summary>端口不标记 VLAN，在 WMI 中以接入模式和 VLAN ID 0 表示。</summary>
        Off = 4
    }

    // WMI: Msvm_EthernetSwitchPortVlanSettingData.PvlanMode
    /// <summary>专用 VLAN 中的端口隔离角色。</summary>
    public enum PvlanMode
    {
        /// <summary>不使用专用 VLAN 角色。</summary>
        None = 0,
        /// <summary>隔离端口。</summary>
        Isolated = 1,
        /// <summary>社区端口。</summary>
        Community = 2,
        /// <summary>混杂端口。</summary>
        Promiscuous = 3
    }

    // WMI: Msvm_EthernetSwitchPortSecuritySettingData.MonitorMode
    /// <summary>虚拟交换机端口镜像的角色。</summary>
    public enum PortMonitorMode
    {
        /// <summary>不参与端口镜像。</summary>
        None = 0,
        /// <summary>接收镜像流量的目标端口。</summary>
        Destination = 1,
        /// <summary>提供被镜像流量的源端口。</summary>
        Source = 2
    }


    /// <summary>聚合多个 Hyper-V 网络 WMI 类的网卡设置。</summary>
    /// <remarks>包含网卡设置与采样数据，修改通过相应服务提交。设备和交换机分别用 DeviceId、SwitchId 标识，名称仅供显示。</remarks>
    public partial class VmNetworkAdapter
    {
        /// <summary>当前发送速率，单位为字节每秒。</summary>
        public ulong SendBytesPerSecond { get => _sendBytesPerSecond; set => _sendBytesPerSecond = value; }
        private ulong _sendBytesPerSecond;

        /// <summary>当前接收速率，单位为字节每秒。</summary>
        public ulong ReceiveBytesPerSecond { get => _receiveBytesPerSecond; set => _receiveBytesPerSecond = value; }
        private ulong _receiveBytesPerSecond;

        /// <summary>当前速率是否为有效采样结果。</summary>
        public bool HasNetworkSpeedSample { get => _hasNetworkSpeedSample; set => _hasNetworkSpeedSample = value; }
        private bool _hasNetworkSpeedSample;

        /// <summary>本次速率采样的状态与时间；缺测时保留上次有效速率。</summary>
        public PerformanceSampleInfo PerformanceSample { get => _performanceSample; set => _performanceSample = value; }
        private PerformanceSampleInfo _performanceSample = new(PerformanceSampleState.NotSampled, default);

        internal string Id { get; set; } = string.Empty;

        /// <summary>虚拟网卡的设备 GUID；尚未从服务取得有效身份时为 Guid.Empty。</summary>
        public Guid DeviceId
        {
            get
            {
                // 标准网卡为 Microsoft:VMGUID\DEVICEGUID；旧版网卡末尾另有 \0。
                var segments = Id.Split('\\');
                return segments.Length > 1 && Guid.TryParse(segments[1], out var id) ? id : Guid.Empty;
            }
        }

        /// <summary>是否为第 1 代虚拟机使用的旧版网卡（需在关机状态添加，且不支持硬件加速）；false 表示标准网卡。</summary>
        public bool IsLegacy
        {
            get => _isLegacy ?? Id.Split('\\').Length >= 3;
            set => _isLegacy = value;
        }
        private bool? _isLegacy;

        /// <summary>虚拟网卡名称。</summary>
        public string Name { get => _name; set => _name = value; }
        private string _name = string.Empty;

        // 指示网卡是否已连接（模拟网线插拔）。 WMI: Msvm_EthernetPortAllocationSettingData.EnabledState (2=true, 3=false)
        /// <summary>网卡连接开关，表示模拟网线是否接通。</summary>
        public bool IsConnected { get => _isConnected; set => _isConnected = value; }
        private bool _isConnected;

        // 原始交换机身份：空串为未连接，null 为查询未能确定名称；文案不参与业务判定。
        // WMI: Msvm_EthernetPortAllocationSettingData.HostResource
        private string? _switchIdentity = string.Empty;
        /// <summary>原始交换机名称；空字符串表示未连接，null 表示查询未确定。已有选择会拒绝空白或 WMI_ 占位覆盖。</summary>
        internal string? SwitchIdentity
        {
            get => _switchIdentity;
            set
            {
                // 保留已有有效选择，避免一次不完整刷新覆盖它。
                if (_switchIdentity != string.Empty &&
                    (string.IsNullOrWhiteSpace(value) || value.StartsWith("WMI_"))) return;
                if (_switchIdentity == value) return;
                _switchIdentity = value;
            }
        }

        /// <summary>查询得到的目标交换机 GUID；无连接目标或无法确认时为 null。修改连接时显式向 UpdateConnectionAsync 传入目标 GUID。</summary>
        public Guid? SwitchId { get; internal set; }

        /// <summary>交换机的显示名称；修改此值不改变连接目标，连接操作仅使用显式传入的交换机 GUID。</summary>
        public string SwitchName
        {
            get => _switchIdentity == null ? Properties.Resources.Common_UnknownSwitch
                : _switchIdentity.Length == 0 ? Properties.Resources.Status_Unconnected : _switchIdentity;
            set
            {
                SwitchIdentity = IsLegacySwitchLabel(value, "Status_Unconnected") ? string.Empty
                    : IsLegacySwitchLabel(value, "Common_UnknownSwitch") ? null : value;
            }
        }

        private static bool IsLegacySwitchLabel(string value, string resourceName) =>
            value == Properties.Resources.ResourceManager.GetString(resourceName, CultureInfo.GetCultureInfo("en-US")) ||
            value == Properties.Resources.ResourceManager.GetString(resourceName, CultureInfo.GetCultureInfo("zh-CN")) ||
            value == Properties.Resources.ResourceManager.GetString(resourceName, CultureInfo.GetCultureInfo("zh-TW"));

        /// <summary>虚拟网卡 MAC 地址。</summary>
        public string MacAddress { get => _macAddress; set => _macAddress = value; }
        private string _macAddress = string.Empty;
        /// <summary>宿主是否已为此网卡报告非空 MAC 地址。</summary>
        public bool HasReportedMac { get; internal set; } = true;

        // 指示 MAC 地址是否为静态配置。 WMI: Msvm_SyntheticEthernetPortSettingData.StaticMacAddress
        /// <summary>是否使用静态 MAC 地址配置。</summary>
        public bool IsStaticMac { get => _isStaticMac; set => _isStaticMac = value; }
        private bool _isStaticMac;

        /// <summary>网卡 IP 地址的可变列表。</summary>
        public List<string> IpAddresses { get => _ipAddresses; set => _ipAddresses = value; }
        private List<string> _ipAddresses = new List<string>();

        /// <summary>是否允许 MAC 地址欺骗。</summary>
        public bool MacSpoofingAllowed { get => _macSpoofingAllowed; set => _macSpoofingAllowed = value; }
        private bool _macSpoofingAllowed;

        /// <summary>是否启用 DHCP 防护。</summary>
        public bool DhcpGuardEnabled { get => _dhcpGuardEnabled; set => _dhcpGuardEnabled = value; }
        private bool _dhcpGuardEnabled;

        /// <summary>是否启用路由器通告防护。</summary>
        public bool RouterGuardEnabled { get => _routerGuardEnabled; set => _routerGuardEnabled = value; }
        private bool _routerGuardEnabled;

        /// <summary>是否允许来宾对该网卡进行组队。</summary>
        public bool TeamingAllowed { get => _teamingAllowed; set => _teamingAllowed = value; }
        private bool _teamingAllowed;

        /// <summary>端口广播、组播等风暴流量的速率上限，单位为包/秒；0 表示不限制。参见 <see cref="VmNetworkFields.StormLimit"/>。</summary>
        public uint StormLimit { get => _stormLimit; set => _stormLimit = value; }
        private uint _stormLimit;

        /// <summary>端口镜像的源、目标或禁用角色。</summary>
        public PortMonitorMode MonitorMode { get => _monitorMode; set => _monitorMode = value; }
        private PortMonitorMode _monitorMode;


        /// <summary>是否启用虚拟机队列 VMQ。</summary>
        public bool VmqEnabled { get => _vmqEnabled; set => _vmqEnabled = value; }
        private bool _vmqEnabled;

        /// <summary>是否启用 IPsec 任务卸载。</summary>
        public bool IpsecOffloadEnabled { get => _ipsecOffloadEnabled; set => _ipsecOffloadEnabled = value; }
        private bool _ipsecOffloadEnabled;

        /// <summary>是否启用单根 I/O 虚拟化 SR-IOV。</summary>
        public bool SriovEnabled { get => _sriovEnabled; set => _sriovEnabled = value; }
        private bool _sriovEnabled;

        /// <summary>VLAN 工作模式。</summary>
        public VlanOperationMode VlanMode { get => _vlanMode; set => _vlanMode = value; }
        private VlanOperationMode _vlanMode;

        /// <summary>接入模式下的 VLAN ID。</summary>
        public int AccessVlanId { get => _accessVlanId; set => _accessVlanId = value; }
        private int _accessVlanId;

        /// <summary>中继模式下的本征 VLAN ID。</summary>
        public int NativeVlanId { get => _nativeVlanId; set => _nativeVlanId = value; }
        private int _nativeVlanId;

        /// <summary>中继模式下允许通过的 VLAN ID 可变列表。</summary>
        public List<int> TrunkAllowedVlanIds { get => _trunkAllowedVlanIds; set => _trunkAllowedVlanIds = value; }
        private List<int> _trunkAllowedVlanIds = new List<int>();

        /// <summary>混杂端口允许通信的辅助 VLAN ID。</summary>
        public List<int> PvlanSecondaryIds { get; set; } = [];

        /// <summary>复制当前网卡配置副本，并为各可变列表建立独立副本。</summary>
        /// <returns>网卡配置的独立副本，各可变列表单独复制。</returns>
        public VmNetworkAdapter Clone()
        {
            var copy = (VmNetworkAdapter)MemberwiseClone();
            copy.IpAddresses = [.. IpAddresses];
            copy.TrunkAllowedVlanIds = [.. TrunkAllowedVlanIds];
            copy.PvlanSecondaryIds = [.. PvlanSecondaryIds];
            return copy;
        }

        /// <summary>专用 VLAN 的主 VLAN ID。</summary>
        public int PvlanPrimaryId { get => _pvlanPrimaryId; set => _pvlanPrimaryId = value; }
        private int _pvlanPrimaryId;

        /// <summary>专用 VLAN 的辅助 VLAN ID。</summary>
        public int PvlanSecondaryId { get => _pvlanSecondaryId; set => _pvlanSecondaryId = value; }
        private int _pvlanSecondaryId;

        /// <summary>专用 VLAN 端口角色。</summary>
        public PvlanMode PvlanMode { get => _pvlanMode; set => _pvlanMode = value; }
        private PvlanMode _pvlanMode;


        /// <summary>最低保留带宽，单位 bit/s。</summary>
        public ulong BandwidthReservationBitsPerSecond { get => _bandwidthReservationBitsPerSecond; set => _bandwidthReservationBitsPerSecond = value; }
        private ulong _bandwidthReservationBitsPerSecond;

        /// <summary>最大带宽限制，单位 bit/s。</summary>
        public ulong BandwidthLimitBitsPerSecond { get => _bandwidthLimitBitsPerSecond; set => _bandwidthLimitBitsPerSecond = value; }
        private ulong _bandwidthLimitBitsPerSecond;


    }
}
