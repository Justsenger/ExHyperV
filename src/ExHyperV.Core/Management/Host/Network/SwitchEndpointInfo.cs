namespace ExHyperV.Models
{
    /// <summary>
    /// 交换机端点的显示摘要，包含虚拟机网卡或宿主网卡。
    /// </summary>
    public class SwitchEndpointInfo
    {
        /// <summary>来宾虚拟机 GUID，宿主端口为空。</summary>
        public Guid? VmId { get; init; }
        /// <summary>来宾网卡设备 GUID，宿主端口为空。</summary>
        public Guid? DeviceId { get; init; }
        /// <summary>目标交换机 GUID。</summary>
        public Guid? SwitchId { get; init; }
        /// <summary>是否已接通目标交换机。</summary>
        public bool IsConnected { get; init; }
        /// <summary>宿主端口的接口 GUID。</summary>
        public Guid? ConnectionId { get; init; }
        /// <summary>此端口上观察到的全部单播地址。</summary>
        public IReadOnlyList<string> IpAddresses { get; init; } = [];
        /// <summary>接入交换机的虚拟机名称或宿主管理操作系统名称。</summary>
        /// <fielddoc>
        /// <meaning>接入交换机的虚拟机名称或宿主管理操作系统名称。</meaning>
        /// </fielddoc>
        public string Name { get; set; } = string.Empty;       // VM 名，或主机管理 OS 显示名
        /// <summary>该端点是否为管理操作系统端口。</summary>
        public bool IsManagementOs { get; init; }

        /// <summary>交换机端点的 MAC 地址。</summary>
        /// <fielddoc>
        /// <meaning>交换机端点的 MAC 地址。</meaning>
        /// </fielddoc>
        public string MacAddress { get; set; } = string.Empty;
        /// <summary>从已取得的地址中选出的端点 IPv4 地址。</summary>
        /// <fielddoc>
        /// <meaning>从已取得的地址中选出的端点 IPv4 地址。</meaning>
        /// <values kind="format">IPv4 地址文本，例如 192.168.1.10；未取得时为空字符串。</values>
        /// </fielddoc>
        public string IpAddress { get; set; } = string.Empty;  // 主 IPv4（已由 Ipv4.SelectBest 择优）
    }
}