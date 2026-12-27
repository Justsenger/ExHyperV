using System.Diagnostics;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services
{
    /// <summary>读取和配置本机 Hyper-V 虚拟交换机及 ICS 上游共享关系。</summary>
    /// <remarks>需要 Hyper-V 与网络管理权限，修改可能短暂中断宿主或虚拟机网络。同一宿主的 Core 网络修改串行执行；结果未知时保留现场，先核对实际状态。</remarks>
    public static partial class HyperVSwitchService
    {

        // ── VM 适配器查询 ─────────────────────────────────────────────────
        private static async Task<List<SwitchEndpointInfo>> GetVmAdaptersOnSwitchAsync(Guid switchGuid)
        {
            var result = new List<SwitchEndpointInfo>();

            if (switchGuid == Guid.Empty) return result;

            // 查所有 Msvm_EthernetPortAllocationSettingData
            var allocResp = await WmiApi.QueryAsync(
                "SELECT * FROM Msvm_EthernetPortAllocationSettingData",
                obj => new ManagementObject(obj.Scope, obj.Path, null),
                WmiScope.HyperV);

            if (!allocResp.Success || allocResp.Data == null) return result;

            var tasks = allocResp.Data.Select(async allocObj =>
            {
                using (allocObj)
                {
                    var hostResourceRaw = allocObj["HostResource"];
                    if (!(hostResourceRaw is string[] hostResource) || hostResource.Length == 0)
                        return (SwitchEndpointInfo?)null;

                    if (VmNetworkService.TargetSwitchId(hostResource[0]) != switchGuid) return null;

                    // alloc 的 Parent 指向 Msvm_SyntheticEthernetPortSettingData
                    string parentPath = allocObj["Parent"]?.ToString() ?? string.Empty;
                    if (string.IsNullOrEmpty(parentPath)) return null;

                    var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
                    try
                    {
                        using var portSetting = new ManagementObject(ms, new ManagementPath(parentPath), null);
                        portSetting.Get();

                        string rawMac = portSetting["Address"]?.ToString() ?? string.Empty;
                        string mac = MacAddress.Format(rawMac);

                        // 从 portSetting 找所属 VM
                        var vmSettingsResp = await WmiApi.QueryRelatedAsync(
                            portSetting, "Msvm_VirtualSystemSettingData",
                            obj => new ManagementObject(obj.Scope, obj.Path, null), "Msvm_VirtualSystemSettingDataComponent");

                        if (!vmSettingsResp.Success || vmSettingsResp.Data == null || vmSettingsResp.Data.Count == 0)
                            return null;

                        using var vmSetting = vmSettingsResp.Data[0];
                        if (!Guid.TryParse(vmSetting["VirtualSystemIdentifier"]?.ToString(), out var vmId)) return null;
                        var vmResp = await WmiApi.QueryRelatedAsync(vmSetting, "Msvm_ComputerSystem",
                            obj => obj["ElementName"]?.ToString() ?? "", "Msvm_SettingsDefineState");
                        if (vmResp.Data?.FirstOrDefault() is not { } vmName) return null;
                        var adapter = new VmNetworkAdapter
                        {
                            Id = portSetting["InstanceID"]?.ToString() ?? "", MacAddress = mac,
                            HasReportedMac = rawMac.Length > 0
                        };
                        try { await VmNetworkService.FillDynamicIpsAsync(vmId, [adapter]); }
                        catch (Exception ex) { CoreDiagnostics.Report("AdapterAddressLookupFailed", error: ex); }
                        return new SwitchEndpointInfo
                        {
                            VmId = vmId, DeviceId = adapter.DeviceId, SwitchId = switchGuid,
                            Name = vmName, MacAddress = mac, IpAddresses = adapter.IpAddresses ?? [],
                            IpAddress = Ipv4.SelectBest(string.Join(",", adapter.IpAddresses ?? [])),
                            IsConnected = VmNetworkService.ConnectionEnabled(allocObj["EnabledState"]?.ToString(), hostResource)
                        };
                    }
                    catch (Exception ex)
                    {
                        CoreDiagnostics.Report("SwitchAdapterQueryFailed", error: ex);
                        return null;
                    }
                }
            });

            var taskResults = await Task.WhenAll(tasks);
            result.AddRange(taskResults.Where(a => a != null).Cast<SwitchEndpointInfo>());
            return result;
        }

        // ══════════════════════════════════════════════════════════════════
        //  GetNetworkInfoAsync — WmiApi
        // ══════════════════════════════════════════════════════════════════
        /// <summary>读取交换机的二层绑定、宿主管理口、物理接口和活跃的三层隧道。</summary>
        /// <returns>交换机及上游接口清单。宿主接口或交换机清单读取失败时抛出异常。逐交换机识别问题见 StateError。</returns>
        public static async Task<(List<SwitchInfo> Switches, List<SwitchUpstreamAdapter> PhysicalAdapters)> GetNetworkInfoAsync()
        {
            var (switches, inventory) = await ReadNetworkInfoAsync(ReadHostInterfacesAsync, ComApi.GetConnectionsAsync,
                context => GetSwitchListAsync(requireSuccess: true, readContext: context));
            var management = switches.SelectMany(sw => sw.HostPorts).Select(p => p.ConnectionId).ToHashSet();
            var adapters = inventory.Where(a => !a.IsManagementPort && !management.Contains(a.ConnectionId))
                .Concat(switches.SelectMany(sw => sw.Uplinks)).DistinctBy(a => a.ConnectionId).ToList();
            return (switches, adapters);
        }

        // One display refresh owns these DTO reads. Configuration transactions do not use this context.
        internal sealed class SwitchDisplayReadContext(
            Task<List<SwitchUpstreamAdapter>> physicalAdapters,
            Func<Task<ApiResponse<List<IcsConnection>>>> readConnections)
        {
            internal Task<List<SwitchUpstreamAdapter>> PhysicalAdapters { get; } = physicalAdapters;
            internal Lazy<Task<ApiResponse<List<IcsConnection>>>> Connections { get; } = new(readConnections);
            internal Lazy<Task<IReadOnlyList<string>>> WinNatPrefixes { get; } = new(GetWinNatPrefixesAsync);
        }

        internal static Task<(List<SwitchInfo> Switches, List<SwitchUpstreamAdapter> PhysicalAdapters)> ReadNetworkInfoAsync(
            Func<Task<List<SwitchUpstreamAdapter>>> readAdapters,
            Func<Task<ApiResponse<List<IcsConnection>>>> readConnections,
            Func<SwitchDisplayReadContext, Task<List<SwitchInfo>>> readSwitches)
            => Task.Run(async () =>
            {
                try
                {
                    // Start every reader on a worker: ManagementObject property access can issue synchronous WMI.
                    var adapterTask = readAdapters();
                    var readContext = new SwitchDisplayReadContext(adapterTask, readConnections);
                    var switchTask = readSwitches(readContext);
                    await Task.WhenAll(switchTask, adapterTask).ConfigureAwait(false);
                    return (await switchTask.ConfigureAwait(false), await adapterTask.ConfigureAwait(false));
                }
                catch (Exception ex)
                {
                    CoreDiagnostics.Report("NetworkInfoQueryFailed", error: ex);
                    throw;
                }
            });

        internal sealed record NetAdapterMeta(Guid Guid, string PnPDeviceId, bool HardwareInterface, bool Hidden);

        internal sealed record ConnectionProfileMeta(uint InterfaceIndex, string Name, int Ipv4Connectivity, int Ipv6Connectivity);

        internal static AdapterMediaKind ClassifyMediaKind(int ndisPhysicalMedium, bool connectorPresent, string description)
        {
            if (ndisPhysicalMedium is 1 or 9) return AdapterMediaKind.WiFi;
            if (ndisPhysicalMedium == 8) return AdapterMediaKind.Cellular;
            if (ndisPhysicalMedium == 14) return AdapterMediaKind.Wired;
            if (!connectorPresent)
            {
                if (description.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase))
                    return AdapterMediaKind.Other;
                return AdapterMediaKind.Tunnel;
            }
            if (ndisPhysicalMedium == 0)
            {
                if (description.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase))
                    return AdapterMediaKind.Other;
                return AdapterMediaKind.Wired;
            }
            return AdapterMediaKind.Other;
        }

        private static async Task<(Dictionary<Guid, NetAdapterMeta> ByGuid, Dictionary<uint, ConnectionProfileMeta> Profiles)>
            ReadAdapterMetadataAsync()
        {
            var metaResp = await WmiApi.QueryCimAsync(
                "SELECT InterfaceGuid, PnPDeviceID, HardwareInterface, Hidden FROM MSFT_NetAdapter",
                p => new NetAdapterMeta(ParsePortId(p["InterfaceGuid"]?.ToString()), p["PnPDeviceID"]?.ToString() ?? "",
                    Convert.ToBoolean(p["HardwareInterface"] ?? false), Convert.ToBoolean(p["Hidden"])), WmiScope.StdCimV2);
            RequireSuccess(metaResp);
            var byGuid = (metaResp.Data ?? []).Where(a => a.Guid != Guid.Empty).DistinctBy(a => a.Guid).ToDictionary(a => a.Guid);

            var profiles = new Dictionary<uint, ConnectionProfileMeta>();
            var profileResp = await WmiApi.QueryCimAsync(
                "SELECT InterfaceIndex, Name, IPv4Connectivity, IPv6Connectivity FROM MSFT_NetConnectionProfile",
                p => new ConnectionProfileMeta(
                    Convert.ToUInt32(p["InterfaceIndex"] ?? 0),
                    p["Name"]?.ToString() ?? string.Empty,
                    Convert.ToInt32(p["IPv4Connectivity"] ?? 0),
                    Convert.ToInt32(p["IPv6Connectivity"] ?? 0)),
                WmiScope.StdCimV2);
            if (profileResp.Success && profileResp.Data != null)
            {
                foreach (var prof in profileResp.Data)
                {
                    if (prof.InterfaceIndex != 0 && !profiles.ContainsKey(prof.InterfaceIndex))
                        profiles[prof.InterfaceIndex] = prof;
                }
            }

            return (byGuid, profiles);
        }

        private static async Task<List<SwitchUpstreamAdapter>> QueryAdaptersAsync(bool includeVirtualTunnels)
        {
            var inventory = await ReadHostInterfacesAsync();
            return inventory.Where(a => !a.IsManagementPort && (includeVirtualTunnels || a.MediaKind != AdapterMediaKind.Tunnel)).ToList();
        }

        // 保留实际连接 GUID，按 PnP 身份关联物理设备；NDIS 占位接口不参与 ICS 连接选择。
        private static Task<List<SwitchUpstreamAdapter>> GetPhysicalAdaptersAsync()
            => QueryAdaptersAsync(includeVirtualTunnels: false);

        /// <summary>获取全部可用于虚拟交换机上游的活跃连接适配器（包含物理以太网/Wi-Fi/蜂窝移动及 L3 虚拟隧道适配器）。</summary>
        /// <returns>按介质与能力标注的上游适配器列表。</returns>
        public static Task<List<SwitchUpstreamAdapter>> GetAllUpstreamAdaptersAsync()
            => QueryAdaptersAsync(includeVirtualTunnels: true);

        /// <summary>筛选已找到 Hyper-V 外部端口的宿主物理网卡。</summary>
        /// <returns>桥接候选列表；未在此排除其他交换机占用或断开链路，提交前仍需校验。</returns>
        public static async Task<List<SwitchUpstreamAdapter>> GetBridgeableAdaptersAsync()
            => (await GetPhysicalAdaptersAsync()).Where(a => !string.IsNullOrEmpty(a.ExternalPortPath)).ToList();

        // ── 虚拟交换机列表 ───────────────────────────────────────────────
        private static async Task<List<SwitchInfo>> GetSwitchListAsync(
            bool requireSuccess = false, SwitchDisplayReadContext? readContext = null)
        {
            var switchObjects = await WmiApi.QueryAsync(
                "SELECT * FROM Msvm_VirtualEthernetSwitch",
                obj => new ManagementObject(obj.Scope, obj.Path, null),
                WmiScope.HyperV);

            if (!switchObjects.Success || switchObjects.Data == null)
            {
                CoreDiagnostics.Report("SwitchListQueryFailed", details: $"errorCode={switchObjects.Code} errorKind={switchObjects.ErrorKind}");
                if (requireSuccess) throw new InvalidOperationException(switchObjects.Error);
                return new List<SwitchInfo>();
            }

            var tasks = switchObjects.Data.Select(async switchObj =>
            {
                using (switchObj)
                {
                    try { return await ParseSwitchInfoAsync(switchObj, readContext); }
                    catch (Exception ex) when (readContext != null || ex is SwitchPortReadException)
                    {
                        // A runtime port can outlive its configuration association.
                        // Keep this switch visible without losing every healthy switch.
                        // Configuration transactions still use the strict reader below.
                        CoreDiagnostics.Report("SwitchProjectionFailed", error: ex);
                        return new SwitchInfo
                        {
                            SwitchName = switchObj["ElementName"]?.ToString() ?? string.Empty,
                            Id = switchObj["Name"]?.ToString() ?? string.Empty,
                            StateError = SR.Network_PortStateUnavailable
                        };
                    }
                }
            });

            var results = await Task.WhenAll(tasks);
            return results.Where(s => s != null).Cast<SwitchInfo>().ToList();
        }

        private static async Task<SwitchInfo?> ParseSwitchInfoAsync(
            ManagementObject switchObj, SwitchDisplayReadContext? readContext)
        {
            string switchName = switchObj["ElementName"]?.ToString() ?? string.Empty;
            if (string.IsNullOrEmpty(switchName)) return null;

            string switchGuid = switchObj["Name"]?.ToString() ?? string.Empty;

            string switchId = string.Empty;
            var settingResponse = await WmiApi.QueryRelatedAsync(
                switchObj,
                "Msvm_VirtualEthernetSwitchSettingData",
                obj => obj["VirtualSystemIdentifier"]?.ToString() ?? string.Empty,
                associationClass: "Msvm_SettingsDefineState");

            if (settingResponse.Success && settingResponse.Data?.Count > 0)
                switchId = settingResponse.Data[0];

            var switchGuidValue = Guid.Parse(switchGuid);
            var ports = await GetPortAllocationsAsync(switchObj);
            bool hasInternal = ports.Any(p => p.Kind == PortConnectionKind.Internal);
            HashSet<Guid> hostIds = hasInternal ? await GetHostConnectionIdsAsync(switchGuidValue) : [];
            if (hasInternal && hostIds.Count == 0)
            {
                // Private -> Internal 切换时内部端口配置先于 Msvm_ActiveConnection / Msvm_InternalEthernetPort 就绪。
                // 短暂重读以等待 Hyper-V 端口绑定完成，避免并发轮询误报读取异常。
                int maxRetries = IsConfigurationInProgress ? 16 : 4;
                for (int retry = 0; retry < maxRetries && hasInternal && hostIds.Count == 0; retry++)
                {
                    await Task.Delay(150);
                    ports = await GetPortAllocationsAsync(switchObj);
                    hasInternal = ports.Any(p => p.Kind == PortConnectionKind.Internal);
                    hostIds = hasInternal ? await GetHostConnectionIdsAsync(switchGuidValue) : [];
                }
            }
            var externalPorts = ports.Where(p => p.Kind == PortConnectionKind.External).SelectMany(p => p.HostResources)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var inventory = await (readContext?.PhysicalAdapters ?? ReadHostInterfacesAsync());
            var uplinks = ProjectUplinks(externalPorts, inventory);
            string resolvedId = string.IsNullOrEmpty(switchId) ? switchGuid : switchId;
            var hostPorts = ProjectHostPorts(hostIds, inventory);
            var networkState = await ReadSwitchNetworkStateAsync(uplinks.Count,
                uplinks.FirstOrDefault()?.ConnectionId ?? Guid.Empty, () => Task.FromResult(Guid.Empty), readContext, hostIds);

            HyperVSwitchKind switchKind = uplinks.Count > 0
                ? HyperVSwitchKind.External
                : hasInternal
                    ? HyperVSwitchKind.Internal
                    : HyperVSwitchKind.Private;

            SwitchMode finalMode = networkState.Type;
            SwitchNatEngine natEngine = SwitchNatEngine.None;
            string? subnetPrefix = null;

            if (switchKind == HyperVSwitchKind.Internal)
            {
                var hcn = TryQueryHcnSubnetPrefix(resolvedId)
                    ?? (!string.Equals(resolvedId, switchGuid, StringComparison.OrdinalIgnoreCase) ? TryQueryHcnSubnetPrefix(switchGuid) : null);
                IReadOnlyList<string> winNatPrefixes = await (readContext?.WinNatPrefixes.Value ?? GetWinNatPrefixesAsync());
                (finalMode, natEngine, subnetPrefix) = ResolveInternalNatState(
                    resolvedId, networkState.Type, hcn, winNatPrefixes, hostPorts.SelectMany(a => a.Ipv4Addresses).ToArray());
            }

            var privatePorts = natEngine == SwitchNatEngine.IcsShared ? networkState.PrivateIds
                : hostPorts.Where(port => natEngine == SwitchNatEngine.HcnManaged && hostPorts.Count == 1 ||
                    subnetPrefix != null && port.Ipv4Addresses.Any(ip => IsIpv4InCidr(ip, subnetPrefix)))
                    .Select(port => port.ConnectionId).ToArray();
            if (natEngine == SwitchNatEngine.IcsShared)
            {
                var prefixes = hostPorts.Where(port => privatePorts.Contains(port.ConnectionId)).SelectMany(port => port.Ipv4Prefixes).Distinct().ToArray();
                subnetPrefix = prefixes.Length == 1 ? prefixes[0] : null;
            }

            return new SwitchInfo
            {
                NatHostPortIds = privatePorts,
                SwitchName = switchName,
                SwitchType = finalMode,
                SwitchKind = switchKind,
                NatEngine = natEngine,
                SubnetPrefix = subnetPrefix,
                AllowManagementOS = hasInternal,
                Id = resolvedId,
                HostPorts = hostPorts,
                Uplinks = uplinks,
                Upstream = switchKind == HyperVSwitchKind.External && uplinks.Count == 1 ? uplinks[0] : networkState.Upstream,
                StateError = hasInternal && hostIds.Count == 0 ? SR.Network_PortStateUnavailable : networkState.StateError
            };
        }

        internal static (SwitchMode Mode, SwitchNatEngine NatEngine, string? SubnetPrefix) ResolveInternalNatState(
            string switchId,
            SwitchMode icsDetectedMode,
            HcnNetwork? hcn,
            IReadOnlyList<string> winNatPrefixes,
            IReadOnlyList<string> hostIpv4Addresses)
        {
            if (hcn?.Managed == true || SwitchConfigurationRules.IsDefaultSwitch(switchId))
                return (SwitchMode.NAT, SwitchNatEngine.HcnManaged, hcn?.Prefix);
            if (icsDetectedMode == SwitchMode.NAT) return (SwitchMode.NAT, SwitchNatEngine.IcsShared, null);
            foreach (string cidr in winNatPrefixes)
            {
                foreach (string ip in hostIpv4Addresses)
                {
                    if (IsIpv4InCidr(ip, cidr))
                        return (SwitchMode.NAT, SwitchNatEngine.WinNat, cidr);
                }
            }
            return (icsDetectedMode, SwitchNatEngine.None, null);
        }

        internal static bool IsIpv4InCidr(string ipText, string cidr)
        {
            if (string.IsNullOrWhiteSpace(ipText) || string.IsNullOrWhiteSpace(cidr)) return false;
            int slash = cidr.IndexOf('/');
            if (slash <= 0) return false;
            if (!IPAddress.TryParse(ipText.Trim(), out IPAddress? ip) || ip.AddressFamily != AddressFamily.InterNetwork) return false;
            if (!IPAddress.TryParse(cidr[..slash].Trim(), out IPAddress? net) || net.AddressFamily != AddressFamily.InterNetwork) return false;
            if (!int.TryParse(cidr[(slash + 1)..].Trim(), out int prefix) || prefix < 0 || prefix > 32) return false;
            byte[] ipBytes = ip.GetAddressBytes();
            byte[] netBytes = net.GetAddressBytes();
            uint ipVal = ((uint)ipBytes[0] << 24) | ((uint)ipBytes[1] << 16) | ((uint)ipBytes[2] << 8) | ipBytes[3];
            uint netVal = ((uint)netBytes[0] << 24) | ((uint)netBytes[1] << 16) | ((uint)netBytes[2] << 8) | netBytes[3];
            uint mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
            return (ipVal & mask) == (netVal & mask);
        }

        internal static bool TryExtractExternalPortId(string path, out Guid adapterId)
        {
            adapterId = Guid.Empty;
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (!IsExternalPortClass(new ManagementPath(path).ClassName)) return false;
            var device = System.Text.RegularExpressions.Regex.Match(path, @"DeviceID=""(?:Microsoft:)?([^""]+)""",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return device.Success && Guid.TryParse(device.Groups[1].Value, out adapterId) && adapterId != Guid.Empty;
        }

        internal static List<SwitchUpstreamAdapter> ProjectUplinks(IEnumerable<string> paths, IReadOnlyList<SwitchUpstreamAdapter> inventory)
        {
            var result = new Dictionary<Guid, SwitchUpstreamAdapter>();
            foreach (var path in paths)
            {
                if (!IsExternalPortClass(new ManagementPath(path).ClassName)) continue;
                if (!TryExtractExternalPortId(path, out var id))
                    throw new SwitchPortReadException(SR.Network_PortStateUnavailable);
                result[id] = inventory.FirstOrDefault(a => a.ConnectionId == id)
                    ?? new SwitchUpstreamAdapter(id, "", "", id.ToString("D"), path, false);
            }
            return result.Values.ToList();
        }

        internal static List<SwitchUpstreamAdapter> ProjectHostPorts(IEnumerable<Guid> ids, IReadOnlyList<SwitchUpstreamAdapter> inventory) =>
            ids.Distinct().Select(id => (inventory.FirstOrDefault(a => a.ConnectionId == id)
                ?? new SwitchUpstreamAdapter(id, "", "", id.ToString("D"), false)) with { IsManagementPort = true }).ToList();

        private static async Task<IReadOnlyList<string>> GetWinNatPrefixesAsync()
        {
            try
            {
                var resp = await WmiApi.QueryCimAsync(
                    "SELECT InternalIPInterfaceAddressPrefix, Active FROM MSFT_NetNat",
                    p => (Prefix: p["InternalIPInterfaceAddressPrefix"]?.ToString() ?? string.Empty,
                          Active: Convert.ToInt32(p["Active"] ?? 0) != 0),
                    WmiScope.StdCimV2);
                if (!resp.Success || resp.Data == null) return [];
                return resp.Data.Where(n => n.Active && !string.IsNullOrWhiteSpace(n.Prefix)).Select(n => n.Prefix).ToList();
            }
            catch
            {
                return [];
            }
        }

        [LibraryImport("computenetwork.dll")]
        private static partial int HcnOpenNetwork(ref Guid id, out IntPtr network, out IntPtr errorRecord);

        [LibraryImport("computenetwork.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int HcnQueryNetworkProperties(IntPtr network, string query, out IntPtr properties, out IntPtr errorRecord);

        [LibraryImport("computenetwork.dll")]
        private static partial int HcnCloseNetwork(IntPtr network);

        internal sealed record HcnNetwork(bool Managed, string? Prefix);

        internal static HcnNetwork? ParseHcnSubnetPrefix(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                var type = root.TryGetProperty("Type", out var value) ? value.ToString() : "";
                bool managed = type.Equals("ICS", StringComparison.OrdinalIgnoreCase) || type.Equals("NAT", StringComparison.OrdinalIgnoreCase);
                var blocks = new List<JsonElement> { root };
                if (root.TryGetProperty("Ipams", out var ipams) && ipams.ValueKind == JsonValueKind.Array)
                    blocks.AddRange(ipams.EnumerateArray());
                foreach (var block in blocks)
                    if (block.ValueKind == JsonValueKind.Object && block.TryGetProperty("Subnets", out var subs) && subs.ValueKind == JsonValueKind.Array)
                        foreach (var subnet in subs.EnumerateArray())
                            if (subnet.ValueKind == JsonValueKind.Object && subnet.TryGetProperty("AddressPrefix", out var prefix) &&
                                prefix.ValueKind == JsonValueKind.String && prefix.GetString() is { Length: > 0 } cidr &&
                                cidr.Contains('.')) return new(managed, cidr);
                return new(managed, null);
            }
            catch (JsonException ex) { CoreDiagnostics.Report("SwitchPrefixLookupFailed", error: ex); return null; }
        }

        private static HcnNetwork? TryQueryHcnSubnetPrefix(string? switchGuid)
        {
            if (!Guid.TryParse(switchGuid, out Guid id)) return null;
            try
            {
                int hrOpen = HcnOpenNetwork(ref id, out IntPtr netHandle, out IntPtr err1);
                if (err1 != IntPtr.Zero) Marshal.FreeCoTaskMem(err1);
                if (hrOpen != 0 || netHandle == IntPtr.Zero) return null;
                try
                {
                    int hrQuery = HcnQueryNetworkProperties(netHandle, "{}", out IntPtr propPtr, out IntPtr err2);
                    if (err2 != IntPtr.Zero) Marshal.FreeCoTaskMem(err2);
                    if (hrQuery != 0 || propPtr == IntPtr.Zero) return null;
                    string? json = Marshal.PtrToStringUni(propPtr);
                    Marshal.FreeCoTaskMem(propPtr);
                    return ParseHcnSubnetPrefix(json);
                }
                finally
                {
                    HcnCloseNetwork(netHandle);
                }
            }
            catch
            {
                return null;
            }
        }

        internal static async Task<(SwitchMode Type, SwitchUpstreamAdapter? Upstream, string? StateError, Guid[] PrivateIds)> ReadSwitchNetworkStateAsync(
            int externalPortCount, Guid externalAdapterId, Func<Task<Guid>> readHostConnectionId,
            SwitchDisplayReadContext? readContext = null, IReadOnlyCollection<Guid>? hostIds = null)
        {
            SwitchMode switchType = externalPortCount > 0 ? SwitchMode.Bridge : SwitchMode.Isolated;

            var adapters = await (readContext?.PhysicalAdapters ?? GetPhysicalAdaptersAsync());
            var upstream = externalPortCount == 1 ? adapters.FirstOrDefault(a => a.ConnectionId == externalAdapterId) : null;
            var icsResponse = await (readContext?.Connections.Value ?? ComApi.GetConnectionsAsync());
            string? stateError = !icsResponse.Success ? icsResponse.Error : null;
            Guid[] privateIds = [];
            if (icsResponse.Success && externalPortCount == 0)
            {
                hostIds ??= [await readHostConnectionId()];
                var shared = icsResponse.Data!;
                privateIds = shared.Where(c => hostIds.Contains(c.Id) && c.Enabled && c.Type == 1).Select(c => c.Id).ToArray();
                if (privateIds.Length > 0)
                {
                    switchType = SwitchMode.NAT;
                    var sources = shared.Where(c => c.Enabled && c.Type == 0).ToArray();
                    var source = sources.Length == 1 ? sources[0] : null;
                    upstream = adapters.SingleOrDefault(a => a.ConnectionId == source?.Id);
                    if (source == null) stateError = sources.Length == 0 ? "ICS private connection has no public connection." : "ICS public connection is ambiguous.";
                }
            }

            return (!icsResponse.Success && externalPortCount == 0 && hostIds?.Count != 0 ? SwitchMode.Unknown : switchType, upstream, stateError, privateIds);
        }

        private enum PortConnectionKind { Nothing, Internal, External, VirtualMachine }

        private static PortConnectionKind DeterminePortType(
            ManagementObject portSettings)
        {
            if (portSettings["HostResource"] is string[] hostResource && hostResource.Length > 0)
            {
                var path = new ManagementPath(hostResource[0]);
                if (string.Equals(path.ClassName, "Msvm_ComputerSystem", StringComparison.OrdinalIgnoreCase))
                    return PortConnectionKind.Internal;

                if (IsExternalPortClass(path.ClassName))
                    return PortConnectionKind.External;
            }

            string parent = portSettings["Parent"]?.ToString() ?? string.Empty;
            if (!string.IsNullOrEmpty(parent))
            {
                var parentPath = new ManagementPath(parent);
                if (string.Equals(parentPath.ClassName, "Msvm_SyntheticEthernetPortSettingData", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(parentPath.ClassName, "Msvm_EmulatedEthernetPortSettingData", StringComparison.OrdinalIgnoreCase))
                    return PortConnectionKind.VirtualMachine;
            }

            return PortConnectionKind.Nothing;
        }

        // ══════════════════════════════════════════════════════════════════
        //  CreateSwitchAsync — WmiApi
        // ══════════════════════════════════════════════════════════════════
        /// <summary>校验当前主机状态后创建交换机，并按模式建立上游或共享。</summary>
        /// <remarks>在宿主网络锁内重新读取配置。新建隔离模式为 Private，桥接与 NAT 模式保留宿主连接；NAT 使用 ICS，可能替换既有共享并改变私有侧 IPv4/DNS。明确失败才恢复共享并删除本次新交换机；结果未知时保留现场。CoreOperationException.Result 保留错误类别，Steps 的 ResourceId 提供失败时已确认的新交换机 GUID；成功调用不返回该 GUID，需重新查询。</remarks>
        /// <param name="name">新交换机显示名称。</param>
        /// <param name="mode">目标连接模式：桥接、ICS NAT 或隔离。</param>
        /// <param name="upstream">桥接/NAT 使用的当前上游网卡身份；隔离模式可为 null。</param>
        public static Task CreateSwitchAsync(string name, SwitchMode mode, SwitchUpstreamAdapter? upstream) =>
            RunConfigurationAsync(() => CreateSwitchCoreAsync(name, mode, upstream));

        private static async Task CreateSwitchCoreAsync(string name, SwitchMode mode, SwitchUpstreamAdapter? upstream)
        {
            using var diagnosticScope = DiagnosticScope.Begin();
            string? createdPath = null;
            List<IcsConnection>? oldSharing = null;
            try
            {
                // Re-read under the configuration gate; UI snapshots are only for form feedback.
                var existing = await GetSwitchListAsync(requireSuccess: true);
                var physical = await GetPhysicalAdaptersAsync();
                var bridgeable = await GetBridgeableAdaptersAsync();
                var creationError = SwitchConfigurationRules.GetCreationError(name, mode, upstream, existing, physical, bridgeable);
                if (creationError != null) throw new ArgumentException(creationError);
                await ValidateChangeAsync(mode, upstream);
                var sharing = await ComApi.GetConnectionsAsync();
                RequireSuccess(sharing);
                oldSharing = sharing.Data!;
                switch (mode)
                {
                    case SwitchMode.Bridge:
                        if (upstream == null)
                            throw new ArgumentException(SR.Error_ExternalSwitchRequiresPhysicalAdapter);
                        // 桥接：外部端口 + 主机管理端口都加，主机与虚拟机一同接入该外部交换机
                        // (会生成 vEthernet (交换机名) 主机网卡；桥接下主机连接固定开启，无单独开关)
                        await CreateSwitchWmiAsync(name, isExternal: true, upstream!.ExternalPortPath, allowManagementOS: true, created => createdPath = created);
                        break;

                    case SwitchMode.NAT:
                        await CreateSwitchWmiAsync(name, isExternal: false, null, allowManagementOS: true, created => createdPath = created);
                        await Task.Delay(3000);
                        await SetNatModeAsync(SwitchIdFromPath(createdPath!), upstream!);
                        break;

                    case SwitchMode.Isolated:
                        await CreateSwitchWmiAsync(name, isExternal: false, null, allowManagementOS: false, created => createdPath = created);
                        break;
                }
            }
            catch (Exception ex)
            {
                await FailConfigurationAsync(ex, createdPath == null ? null : async () =>
                    {
                        if (oldSharing != null) await ComApi.RestoreConnectionsAsync(oldSharing);
                        await DestroySwitchPathAsync(createdPath);
                    }, CreatedSwitchSteps(createdPath));
            }
        }

        // 整体放进 Task.Run：首个 await 前的同步 WMI(GetManagementScope/ManagementClass.CreateInstance)及
        // GetHostComputerSystemPath(searcher.Get) 都在调用线程；新建交换机从 UI 线程 await 调到会卡。
        private static Task CreateSwitchWmiAsync(
            string name, bool isExternal, string? externalPortPath, bool allowManagementOS, Action<string> created) => Task.Run(async () =>
        {
            var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);

            string settingXml;
            using (var settingClass = new ManagementClass(ms, new ManagementPath("Msvm_VirtualEthernetSwitchSettingData"), null))
            using (var settingInstance = settingClass.CreateInstance())
            {
                settingInstance["ElementName"] = name;
                settingXml = settingInstance.GetText(TextFormat.CimDtd20);
            }

            // DefineSystem：ResourceSettings 传 null，与 PS 底层 BeginCreateVirtualSwitch 行为一致
            var defineResult = await WmiApi.InvokeWithResultAsync(
                "SELECT * FROM Msvm_VirtualEthernetSwitchManagementService",
                "DefineSystem",
                p =>
                {
                    p["SystemSettings"] = settingXml;
                    p["ResourceSettings"] = null;
                    p["ReferenceConfiguration"] = null;
                },
                WmiScope.HyperV, resultField: "ResultingSystem");

            RequireSuccess(defineResult);

            string createdSwitchPath = defineResult.Data?.SingleOrDefault()
                ?? throw new CoreOperationException(ApiResponse.Fail(SR.Switch_NewIdentityMissingNoCleanup,
                    kind: ApiErrorKind.OutcomeUnknown));
            created(createdSwitchPath);
            using var switchObj = new ManagementObject(ms, new ManagementPath(createdSwitchPath), null);
            string settingPath = await GetSwitchSettingPathAsync(switchObj);

            var resourceXmls = new List<string>();

            if (isExternal && !string.IsNullOrEmpty(externalPortPath))
            {
                string extPortPath = externalPortPath;
                if (string.IsNullOrEmpty(extPortPath))
                    throw new InvalidOperationException(
                        SR.Error_ExternalSwitchRequiresPhysicalAdapter);

                using var extAllocClass = new ManagementClass(ms, new ManagementPath("Msvm_EthernetPortAllocationSettingData"), null);
                using var extAllocInstance = extAllocClass.CreateInstance();
                extAllocInstance["HostResource"] = new string[] { extPortPath };
                resourceXmls.Add(extAllocInstance.GetText(TextFormat.CimDtd20));
            }

            if (allowManagementOS)
            {
                string hostSystemPath = GetHostComputerSystemPath(ms);
                using var intAllocClass = new ManagementClass(ms, new ManagementPath("Msvm_EthernetPortAllocationSettingData"), null);
                using var intAllocInstance = intAllocClass.CreateInstance();
                intAllocInstance["ElementName"] = name;
                intAllocInstance["HostResource"] = new string[] { hostSystemPath };
                resourceXmls.Add(intAllocInstance.GetText(TextFormat.CimDtd20));
            }

            if (resourceXmls.Count > 0)
            {
                var addResult = await WmiApi.InvokeAsync(
                    "SELECT * FROM Msvm_VirtualEthernetSwitchManagementService",
                    "AddResourceSettings",
                    p =>
                    {
                        p["AffectedConfiguration"] = settingPath;
                        p["ResourceSettings"] = resourceXmls.ToArray();
                    },
                    WmiScope.HyperV);

                RequireSuccess(addResult);
            }
        });

        // ══════════════════════════════════════════════════════════════════
        //  DeleteSwitchAsync — WmiApi + ComApi
        // ══════════════════════════════════════════════════════════════════
        /// <summary>关闭相关 ICS 后删除指定交换机；默认交换机受规则保护。</summary>
        /// <remarks>名称在资源锁内解析一次；重名返回 AmbiguousTarget。删除可能影响已连接的虚拟机，已完成步骤可能保留。错误见 CoreOperationException.Result。</remarks>
        /// <param name="switchName">目标交换机的唯一显示名称。</param>
        public static Task DeleteSwitchAsync(string switchName) =>
            RunConfigurationAsync(async () => await DeleteSwitchCoreAsync(await ResolveSwitchIdAsync(switchName)));

        /// <summary>按稳定 GUID 关闭相关 ICS 并删除交换机，默认交换机受保护。</summary>
        /// <param name="switchId">查询返回的交换机 GUID，不受显示名称修改影响。</param>
        /// <remarks>跨 Core 进程串行执行。失败抛出 CoreOperationException，Result 保留失败类别；OutcomeUnknown 时先核实原操作。已完成的 ICS 修改可能保留。</remarks>
        public static Task DeleteSwitchAsync(Guid switchId) =>
            RunConfigurationAsync(() => DeleteSwitchCoreAsync(switchId));

        private static async Task DeleteSwitchCoreAsync(Guid switchId)
        {
            using var diagnosticScope = DiagnosticScope.Begin();
            try
            {
                using var target = await GetSwitchObjectAsync(switchId);
                string? error = SwitchConfigurationRules.GetDeletionError(switchId.ToString("D"));
                if (error != null) throw new SwitchConfigurationConflictException(error);

                await DisableIcsIfPresentAsync(switchId);

                var result = await WmiApi.InvokeAsync(
                    "SELECT * FROM Msvm_VirtualEthernetSwitchManagementService",
                    "DestroySystem",
                    p => p["AffectedSystem"] = target.Path.Path,
                    WmiScope.HyperV);

                RequireSuccess(result);
            }
            catch (SwitchConfigurationConflictException) { throw; }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("SwitchDeletionFailed", error: ex);
                throw ConfigurationFailure(ex);
            }
        }

        // ══════════════════════════════════════════════════════════════════
        //  RenameSwitchAsync — WmiApi
        // ══════════════════════════════════════════════════════════════════
        /// <summary>按稳定 GUID 修改虚拟交换机的显示名称，默认交换机受规则保护。</summary>
        /// <param name="switchId">查询返回的交换机 GUID。</param>
        /// <param name="newName">目标显示名称（自动去除首尾空白）。</param>
        /// <remarks>在宿主网络锁内重新校验重名与保护规则，通过 ModifySystemSettings 原地修改 ElementName，不中断已连接虚拟机。</remarks>
        public static Task RenameSwitchAsync(Guid switchId, string newName) =>
            RunConfigurationAsync(() => RenameSwitchCoreAsync(switchId, newName));

        private static async Task RenameSwitchCoreAsync(Guid switchId, string newName)
        {
            string trimmed = (newName ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmed))
                throw new ArgumentException(SR.AddSwitch_Validation_NameCannotBeEmpty, nameof(newName));

            var existing = await GetSwitchListAsync(requireSuccess: true);
            using var target = await GetSwitchObjectAsync(switchId);
            string targetId = target["Name"]?.ToString() ?? switchId.ToString("D");
            var error = SwitchConfigurationRules.GetRenameError(targetId, trimmed, existing);
            if (error != null) throw new SwitchConfigurationConflictException(error);

            string currentName = target["ElementName"]?.ToString() ?? string.Empty;
            if (string.Equals(currentName, trimmed, StringComparison.Ordinal)) return;

            string settingPath = await GetSwitchSettingPathAsync(target);
            string settingXml = await Task.Run(() =>
            {
                var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
                using var setting = new ManagementObject(ms, new ManagementPath(settingPath), null);
                setting.Get();
                setting["ElementName"] = trimmed;
                return setting.GetText(TextFormat.CimDtd20);
            });

            var result = await WmiApi.InvokeAsync(
                "SELECT * FROM Msvm_VirtualEthernetSwitchManagementService",
                "ModifySystemSettings",
                p => p["SystemSettings"] = settingXml,
                WmiScope.HyperV);
            RequireSuccess(result);
        }

        // ══════════════════════════════════════════════════════════════════
        //  UpdateSwitchConfigurationAsync — WmiApi + ComApi
        // ══════════════════════════════════════════════════════════════════
        /// <summary>按唯一名称解析交换机身份，再切换连接模式。</summary>
        /// <remarks>名称在宿主网络锁内解析一次，重名返回 AmbiguousTarget。明确失败才尝试恢复；结果未知时停止后续修改及恢复。CoreOperationException.Result 保留失败类别、原始错误和恢复结果，调用方应重新读取实际状态。</remarks>
        /// <param name="switchName">目标交换机的唯一显示名称；可优先使用 GUID 重载。</param>
        /// <param name="mode">目标连接模式：桥接、ICS NAT 或隔离。</param>
        /// <param name="upstream">桥接/NAT 使用的当前上游网卡身份；隔离模式可为 null。</param>
        /// <param name="allowManagementOS">桥接或隔离模式下是否保留宿主连接；NAT 按共享要求处理。</param>
        public static Task UpdateSwitchConfigurationAsync(
            string switchName, SwitchMode mode, SwitchUpstreamAdapter? upstream, bool allowManagementOS) =>
            RunConfigurationAsync(async () => await UpdateSwitchCoreAsync(await ResolveSwitchIdAsync(switchName), mode, upstream, allowManagementOS));

        /// <summary>按稳定 GUID 修改交换机端口和 ICS 共享；在宿主网络锁内重新校验配置。</summary>
        /// <param name="switchId">查询返回的交换机 GUID。</param>
        /// <param name="mode">目标桥接、ICS NAT 或隔离模式。</param>
        /// <param name="upstream">桥接或 NAT 的宿主上游网卡；隔离可为 null。</param>
        /// <param name="allowManagementOS">桥接或隔离时是否保留宿主连接；NAT 按共享要求处理。</param>
        /// <remarks>明确失败时尝试恢复原配置；结果未知时保留现场等待核实。跨进程锁覆盖修改与恢复，CoreOperationException.Result 记录失败类别与原因。</remarks>
        public static Task UpdateSwitchConfigurationAsync(
            Guid switchId, SwitchMode mode, SwitchUpstreamAdapter? upstream, bool allowManagementOS) =>
            RunConfigurationAsync(() => UpdateSwitchCoreAsync(switchId, mode, upstream, allowManagementOS));

        private static async Task UpdateSwitchCoreAsync(
            Guid switchId, SwitchMode mode, SwitchUpstreamAdapter? upstream, bool allowManagementOS)
        {
            using var diagnosticScope = DiagnosticScope.Begin();
            // 预检和状态采集不修改配置；只有实际切换开始后的失败才执行恢复。
            var existing = await GetSwitchListAsync(requireSuccess: true);
            using var target = await GetSwitchObjectAsync(switchId);
            var conflict = SwitchConfigurationRules.GetUpdateConflict(target["Name"]?.ToString() ?? string.Empty,
                mode, upstream, existing);
            if (conflict != null) throw new SwitchConfigurationConflictException(conflict);
            await ValidateChangeAsync(mode, upstream);
            var saved = await CaptureConfigurationAsync(switchId);
            try
            {
                switch (mode)
                {
                    case SwitchMode.Bridge: await SetBridgeModeAsync(switchId, upstream!.ExternalPortPath, allowManagementOS); break;
                    case SwitchMode.NAT: await SetNatModeAsync(switchId, upstream!); break;
                    case SwitchMode.Isolated: await SetIsolatedModeAsync(switchId, allowManagementOS); break;
                    default: throw new ArgumentOutOfRangeException(nameof(mode));
                }
            }
            catch (Exception failure)
            {
                await FailConfigurationAsync(failure, () => RestoreConfigurationAsync(switchId, saved));
            }
        }

        private static async Task ValidateChangeAsync(SwitchMode mode, SwitchUpstreamAdapter? upstream)
        {
            if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
            if (mode == SwitchMode.Isolated) return;
            if (mode == SwitchMode.NAT)
            {
                var hotspot = await ComApi.IsMobileHotspotActiveAsync();
                if (!hotspot.Success)
                    throw new InvalidOperationException(SR.Network_HotspotUnknown(hotspot.Error));
                if (hotspot.Data)
                    throw new InvalidOperationException(SR.Network_HotspotConflict);
            }
            var available = await GetPhysicalAdaptersAsync();
            var actual = available.SingleOrDefault(a => a.ConnectionId == upstream?.ConnectionId &&
                string.Equals(a.DeviceId, upstream.DeviceId, StringComparison.OrdinalIgnoreCase));
            if (actual == null || (mode == SwitchMode.Bridge &&
                (string.IsNullOrEmpty(actual.ExternalPortPath) || actual.ExternalPortPath != upstream!.ExternalPortPath)))
                throw new InvalidOperationException(SR.Network_UpstreamMissing);
            if (mode == SwitchMode.NAT)
            {
                var connections = await ComApi.GetConnectionsAsync();
                RequireSuccess(connections);
                if (!connections.Data!.Any(c => c.Id == actual.ConnectionId))
                    throw new InvalidOperationException(SR.Network_UpstreamMissing);
            }
        }

        /// <summary>ICS 会修改私有侧地址；恢复端口后同时恢复原来的 IPv4 与 DNS 配置。</summary>
        private sealed record HostIpv4Settings(bool Dhcp, string[] Addresses, string[] Masks,
            string[] Gateways, ushort[] GatewayMetrics, string[]? Dns)
        {
            private static string AdapterQuery(Guid id)
                => $"SELECT * FROM Win32_NetworkAdapterConfiguration WHERE SettingID = '{{{id}}}'";

            public static async Task<HostIpv4Settings?> CaptureAsync(Guid id)
            {
                if (id == Guid.Empty) return null;
                // 在 WmiApi 管理的对象生命周期内完成属性提取，保留属性解析失败的诊断。
                var result = await WmiApi.WithFirstAsync(AdapterQuery(id),
                    config => Task.FromResult(ReadSettings(config, id)), WmiScope.CimV2);
                if (!result.Success)
                    throw new InvalidOperationException($"Cannot read host IP configuration: {id}. {result.Error}");
                return result.Data ?? throw new InvalidOperationException($"Host IP adapter is missing: {id}");
            }

            private static HostIpv4Settings ReadSettings(ManagementObject config, Guid id)
            {
                var addresses = config["IPAddress"] as string[] ?? [];
                var masks = config["IPSubnet"] as string[] ?? [];
                if (addresses.Length != masks.Length) throw new InvalidOperationException("Host IP address and subnet arrays differ.");
                var indices = Enumerable.Range(0, addresses.Length).Where(i => !addresses[i].Contains(':')).ToArray();
                var gateways = config["DefaultIPGateway"] as string[] ?? [];
                var metrics = config["GatewayCostMetric"] as ushort[] ?? [];
                var gatewayIndices = Enumerable.Range(0, gateways.Length).Where(i => !gateways[i].Contains(':')).ToArray();
                using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{{{id}}}");
                string configuredDns = key?.GetValue("NameServer") as string ?? "";
                return new HostIpv4Settings((bool)(config["DHCPEnabled"] ?? false),
                    indices.Select(i => addresses[i]).ToArray(), indices.Select(i => masks[i]).ToArray(),
                    gatewayIndices.Select(i => gateways[i]).ToArray(), gatewayIndices.Select(i => i < metrics.Length ? metrics[i] : (ushort)1).ToArray(),
                    string.IsNullOrWhiteSpace(configuredDns) ? null : configuredDns.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries));
            }

            public async Task RestoreAsync(Guid id)
            {
                // 新建回来的主机网卡可能尚未出现在 Win32 配置列表里。
                bool found = false;
                for (int attempt = 0; attempt < 20 && !found; attempt++)
                {
                    var result = await WmiApi.QueryAsync(AdapterQuery(id), config => config.Path.Path, WmiScope.CimV2);
                    if (!result.Success)
                        throw new InvalidOperationException($"Cannot find host IP adapter: {id}. {result.Error}");
                    found = result.Data?.Count == 1;
                    if (!found) await Task.Delay(250);
                }
                if (!found) throw new InvalidOperationException($"Host IP adapter did not reappear: {id}");
                var current = (await CaptureAsync(id))!;
                // DHCP 租约不属于需要还原的静态配置；配置已一致时避免重复启用未连接网卡的 IP。
                if (!MatchesAddressConfiguration(current))
                {
                    if (Dhcp) await InvokeAsync(id, "EnableDHCP");
                    else
                    {
                        if (Addresses.Length == 0) throw new InvalidOperationException("Original static IPv4 configuration had no address; automatic recovery is unavailable.");
                        await InvokeAsync(id, "EnableStatic", ("IPAddress", Addresses), ("SubnetMask", Masks));
                        await InvokeAsync(id, "SetGateways", ("DefaultIPGateway", Gateways), ("GatewayCostMetric", GatewayMetrics));
                    }
                    current = (await CaptureAsync(id))!;
                }
                if (!MatchesDnsConfiguration(current))
                    await InvokeAsync(id, "SetDNSServerSearchOrder", ("DNSServerSearchOrder", Dns));

                var restored = (await CaptureAsync(id))!;
                if (!MatchesAddressConfiguration(restored) || !MatchesDnsConfiguration(restored))
                    throw new InvalidOperationException($"Host IP recovery readback mismatch: {id}");
            }

            private bool MatchesAddressConfiguration(HostIpv4Settings actual)
                => Dhcp == actual.Dhcp && (Dhcp ||
                    (Addresses.SequenceEqual(actual.Addresses) && Masks.SequenceEqual(actual.Masks) &&
                     Gateways.SequenceEqual(actual.Gateways) && GatewayMetrics.SequenceEqual(actual.GatewayMetrics)));

            private bool MatchesDnsConfiguration(HostIpv4Settings actual)
                => (Dns ?? []).SequenceEqual(actual.Dns ?? [], StringComparer.OrdinalIgnoreCase);

            private static async Task InvokeAsync(Guid id, string method, params (string Name, object? Value)[] values)
            {
                var result = await WmiApi.InvokeAsync(AdapterQuery(id), method,
                    parameters => { foreach (var value in values) parameters[value.Name] = value.Value; }, WmiScope.CimV2);
                RequireSuccess(result);
            }
        }

        private sealed record ConfigurationSnapshot(List<PortAllocation> Ports, List<IcsConnection> Sharing,
            Guid HostId, HostIpv4Settings? HostIp);

        private static async Task<ConfigurationSnapshot> CaptureConfigurationAsync(Guid switchId)
        {
            using var sw = await GetSwitchObjectAsync(switchId);
            var ports = await GetPortAllocationsAsync(sw);
            if (ports.Count(p => p.Kind == PortConnectionKind.External) > 1 || ports.Count(p => p.Kind == PortConnectionKind.Internal) > 1)
                throw new InvalidOperationException("Multiple uplink/host ports require explicit configuration.");
            var sharing = await ComApi.GetConnectionsAsync();
            RequireSuccess(sharing);
            var hostId = await GetHostConnectionIdAsync(switchId);
            var ip = await HostIpv4Settings.CaptureAsync(hostId);
            return new(ports, sharing.Data!, hostId, ip);
        }

        private static async Task RestoreConfigurationAsync(Guid switchId, ConfigurationSnapshot saved)
        {
            using var sw = await GetSwitchObjectAsync(switchId);
            string settingPath = await GetSwitchSettingPathAsync(sw);
            string switchName = sw["ElementName"]?.ToString() ?? string.Empty;
            var actual = await GetPortAllocationsAsync(sw);
            var unwanted = actual.Where(p => (p.Kind is PortConnectionKind.External or PortConnectionKind.Internal) &&
                !saved.Ports.Any(savedPort => savedPort.Kind == p.Kind)).ToList();
            await RemoveSwitchPortsAsync(sw, unwanted);
            foreach (var kind in new[] { PortConnectionKind.External, PortConnectionKind.Internal })
            {
                var desired = saved.Ports.SingleOrDefault(p => p.Kind == kind);
                var existing = actual.SingleOrDefault(p => p.Kind == kind);
                if (existing == null && desired != null)
                {
                    // 构造干净的新 Msvm_EthernetPortAllocationSettingData，避免复用已删除端口的旧 InstanceID/GUID 触发 0x80070057。
                    string freshXml = CreatePortAllocationXml(sw.Scope, desired.HostResources,
                        ResolveRestoreElementName(kind, desired.ElementName, switchName));
                    await InvokePortChangeAsync("AddResourceSettings", new[] { freshXml }, settingPath);
                }
                else if (existing != null && desired != null && existing.HostResource != desired.HostResource)
                {
                    using var allocation = new ManagementObject(sw.Scope, new ManagementPath(existing.Path), null);
                    allocation.Get();
                    allocation["HostResource"] = new[] { desired.HostResource };
                    await InvokePortChangeAsync("ModifyResourceSettings", new[] { allocation.GetText(TextFormat.CimDtd20) });
                }
            }
            var restored = await GetPortAllocationsAsync(sw);
            var expectedPorts = saved.Ports.Select(p => (p.Kind, p.HostResource)).ToHashSet();
            if (!expectedPorts.SetEquals(restored.Select(p => (p.Kind, p.HostResource))))
                throw new InvalidOperationException("Switch recovery readback mismatch.");
            Guid hostId = await GetHostConnectionIdAsync(switchId);
            var sharing = saved.Sharing.Select(c => c.Id == saved.HostId && hostId != Guid.Empty ? c with { Id = hostId } : c).ToList();
            await ComApi.RestoreConnectionsAsync(sharing);
            if (saved.HostIp != null)
                await saved.HostIp.RestoreAsync(hostId);
        }

        private static async Task DestroySwitchPathAsync(string path)
        {
            var result = await WmiApi.InvokeAsync("SELECT * FROM Msvm_VirtualEthernetSwitchManagementService",
                "DestroySystem", p => p["AffectedSystem"] = path, WmiScope.HyperV);
            RequireSuccess(result);
        }

        private static async Task InvokePortChangeAsync(string method, string[] resources, string? setting = null)
        {
            var result = await WmiApi.InvokeAsync("SELECT * FROM Msvm_VirtualEthernetSwitchManagementService", method,
                p => { p["ResourceSettings"] = resources; if (setting != null) p["AffectedConfiguration"] = setting; }, WmiScope.HyperV);
            RequireSuccess(result);
        }

        // 仅当本交换机当前确实配了 ICS(即它就是那台 NAT 交换机)时才清理。
        // ICS 全局只有一份共享,无条件 DisableAll 会把别的 NAT 交换机也一并关掉;
        // 按主机私有侧连接 GUID 判断归属，读取失败不能当作共享已关闭。
        private static async Task DisableIcsIfPresentAsync(Guid switchId)
        {
            Guid hostId = await GetHostConnectionIdAsync(switchId);
            var snapshot = await ComApi.GetConnectionsAsync();
            RequireSuccess(snapshot);
            if (snapshot.Data!.Any(c => c.Id == hostId && c.Enabled && c.Type == 1))
                await ComApi.RestoreConnectionsAsync(snapshot.Data!.Select(c => c with { Enabled = false, Type = -1 }).ToList());
        }

        private static async Task SetBridgeModeAsync(Guid switchId, string externalPortPath, bool allowManagementOS = true)
        {
            if (string.IsNullOrEmpty(externalPortPath))
                throw new ArgumentException("Bridge mode requires a physical adapter.");

            // 先确认目标存在；保留已有主机端口，避免破坏其身份与配置。
            string extPortPath = externalPortPath;
            if (string.IsNullOrEmpty(extPortPath))
                throw new InvalidOperationException(
                    SR.Error_ExternalSwitchRequiresPhysicalAdapter);

            var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
            using var switchObj = await GetSwitchObjectAsync(switchId);
            string settingPath = await GetSwitchSettingPathAsync(switchObj);
            var ports = await GetPortAllocationsAsync(switchObj);
            var externalPorts = ports.Where(p => p.Kind == PortConnectionKind.External).ToList();
            bool hasInternal = ports.Any(p => p.Kind == PortConnectionKind.Internal);
            if (externalPorts.Count > 1)
                throw new InvalidOperationException("Multiple uplink ports require explicit teaming configuration.");

            var resourceXmls = new List<string>();
            string? modifiedExternalXml = null;
            if (externalPorts.Count == 0)
            {
                using var extAllocClass = new ManagementClass(ms, new ManagementPath("Msvm_EthernetPortAllocationSettingData"), null);
                using var extAllocInstance = extAllocClass.CreateInstance();
                extAllocInstance["HostResource"] = new string[] { extPortPath };
                resourceXmls.Add(extAllocInstance.GetText(TextFormat.CimDtd20));
            }
            else if (!string.Equals(externalPorts[0].HostResource, extPortPath, StringComparison.OrdinalIgnoreCase))
            {
                // 已是桥接时修改现有上联，不重复添加第二个外部端口。
                using var extAlloc = new ManagementObject(ms, new ManagementPath(externalPorts[0].Path), null);
                extAlloc.Get();
                extAlloc["HostResource"] = new string[] { extPortPath };
                modifiedExternalXml = extAlloc.GetText(TextFormat.CimDtd20);
            }

            // 保留现有主机 vNIC 的身份及端口设置，仅在缺失时补建。
            if (allowManagementOS && !hasInternal)
            {
                string hostSystemPath = GetHostComputerSystemPath(ms);
                if (string.IsNullOrEmpty(hostSystemPath))
                    throw new InvalidOperationException("Cannot find the host computer system.");
                using var intAllocClass = new ManagementClass(ms, new ManagementPath("Msvm_EthernetPortAllocationSettingData"), null);
                using var intAllocInstance = intAllocClass.CreateInstance();
                intAllocInstance["ElementName"] = switchObj["ElementName"]?.ToString() ?? string.Empty;
                intAllocInstance["HostResource"] = new string[] { hostSystemPath };
                resourceXmls.Add(intAllocInstance.GetText(TextFormat.CimDtd20));
            }

            await DisableIcsIfPresentAsync(switchId);

            if (modifiedExternalXml != null)
            {
                var modifyResult = await WmiApi.InvokeAsync(
                    "SELECT * FROM Msvm_VirtualEthernetSwitchManagementService",
                    "ModifyResourceSettings",
                    p => p["ResourceSettings"] = new string[] { modifiedExternalXml },
                    WmiScope.HyperV);
                RequireSuccess(modifyResult);
            }

            if (resourceXmls.Count > 0)
            {
                var addResult = await WmiApi.InvokeAsync(
                    "SELECT * FROM Msvm_VirtualEthernetSwitchManagementService",
                    "AddResourceSettings",
                    p =>
                    {
                        p["AffectedConfiguration"] = settingPath;
                        p["ResourceSettings"] = resourceXmls.ToArray();
                    },
                    WmiScope.HyperV);
                RequireSuccess(addResult);
            }

            // 只有明确要求关闭主机连接，才在上联配置成功后移除主机端口。
            if (!allowManagementOS && hasInternal)
                await RemoveInternalPortsAsync(switchObj, ms);

            var actualPorts = await GetPortAllocationsAsync(switchObj);
            if (!actualPorts.Any(p => p.Kind == PortConnectionKind.External &&
                    string.Equals(p.HostResource, extPortPath, StringComparison.OrdinalIgnoreCase)) ||
                actualPorts.Any(p => p.Kind == PortConnectionKind.Internal) != allowManagementOS)
                throw new InvalidOperationException("Switch port configuration did not match the requested bridge configuration.");
        }

        private static async Task SetNatModeAsync(Guid switchId, SwitchUpstreamAdapter upstream)
        {
            if (upstream == null)
                throw new ArgumentException("NAT mode requires a physical adapter.");

            var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
            using var switchObj = await GetSwitchObjectAsync(switchId);
            await EnsureInternalModeAsync(switchObj, ms);

            // ICS 内部先验证目标，再变更共享；外层事务负责恢复交换机端口和主机 IP。

            Guid privateId = await GetHostConnectionIdAsync(switchId);
            var icsResult = await ComApi.EnableIcsSharingForConnectionsAsync(upstream.ConnectionId, privateId);
            RequireSuccess(icsResult);
        }

        private static async Task SetIsolatedModeAsync(Guid switchId, bool allowManagementOS)
        {
            var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
            using var switchObj = await GetSwitchObjectAsync(switchId);
            if (allowManagementOS)
            {
                await EnsureInternalModeAsync(switchObj, ms);
                await DisableIcsIfPresentAsync(switchId);
                return;
            }

            // 纯隔离模式无需先创建再删除临时宿主 vEthernet，若当前为 NAT 则先关闭 ICS 再拆端口。
            await DisableIcsIfPresentAsync(switchId);
            var ports = await GetPortAllocationsAsync(switchObj);
            // VMMS requires an uplink and host vNIC sharing MAC/IP settings to be detached together (26086).
            await RemoveSwitchPortsAsync(switchObj, ports
                .Where(p => p.Kind is PortConnectionKind.External or PortConnectionKind.Internal).ToList());

            var actualPorts = await GetPortAllocationsAsync(switchObj);
            if (actualPorts.Any(p => p.Kind is PortConnectionKind.External or PortConnectionKind.Internal))
                throw new InvalidOperationException("Switch port configuration did not match the requested isolated configuration.");
        }

        // ── Switch 操作辅助 ───────────────────────────────────────────────

        private static async Task<ManagementObject> GetSwitchObjectAsync(Guid switchId)
        {
            if (switchId == Guid.Empty) throw new ArgumentException(SR.Switch_GuidRequired, nameof(switchId));
            var resp = await WmiApi.QueryAsync(
                $"SELECT * FROM Msvm_VirtualEthernetSwitch WHERE Name = '{switchId:D}'",
                obj => new ManagementObject(obj.Scope, obj.Path, null),
                WmiScope.HyperV);

            RequireSuccess(resp);
            if (resp.Data?.Count == 1) return resp.Data[0];
            foreach (var item in resp.Data ?? []) item.Dispose();
            throw new CoreOperationException(ApiResponse.Fail(SR.Switch_NotUniquelyIdentified(switchId),
                kind: resp.Data?.Count > 1 ? ApiErrorKind.AmbiguousTarget : ApiErrorKind.NotFound));
        }

        private static async Task<string> GetSwitchSettingPathAsync(ManagementObject switchObj)
        {
            var resp = await WmiApi.QueryRelatedAsync(
                switchObj, "Msvm_VirtualEthernetSwitchSettingData",
                obj => obj.Path.Path, "Msvm_SettingsDefineState");

            if (!resp.Success || resp.Data == null || resp.Data.Count == 0)
                throw new InvalidOperationException("Cannot find switch SettingData.");

            return resp.Data[0];
        }

        private sealed record PortAllocation(string Path, PortConnectionKind Kind, string[] HostResources, string ElementName)
        {
            internal string HostResource => HostResources.FirstOrDefault() ?? "";
        }

        private static string CreatePortAllocationXml(ManagementScope ms, string[] hostResources, string? elementName = null)
        {
            using var allocClass = new ManagementClass(ms, new ManagementPath("Msvm_EthernetPortAllocationSettingData"), null);
            using var allocInstance = allocClass.CreateInstance();
            if (!string.IsNullOrWhiteSpace(elementName))
                allocInstance["ElementName"] = elementName;
            allocInstance["HostResource"] = hostResources;
            return allocInstance.GetText(TextFormat.CimDtd20);
        }

        internal static string? ResolveRestoreElementName(bool isInternal, string? savedElementName, string switchName)
        {
            if (!string.IsNullOrWhiteSpace(savedElementName)) return savedElementName;
            return isInternal ? switchName : null;
        }

        private static string? ResolveRestoreElementName(PortConnectionKind kind, string? savedElementName, string switchName)
            => ResolveRestoreElementName(kind == PortConnectionKind.Internal, savedElementName, switchName);
        private sealed class SwitchPortReadException(string message) : InvalidOperationException(message);

        private static bool IsWbemNotFound<T>(ApiResponse<T> response) =>
            !response.Success && response.Code == unchecked((int)0x80041002);

        private static async Task<List<PortAllocation>> GetPortAllocationsAsync(ManagementObject switchObj)
        {
            int maxAttempts = IsConfigurationInProgress ? 16 : 4;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                // 返回值只保留属性副本，避免 QueryRelatedAsync 释放对象后再读取。
                var portPaths = await WmiApi.QueryRelatedAsync(
                    switchObj, "Msvm_EthernetSwitchPort", p => p.Path.Path, "Msvm_SystemDevice");
                if (!portPaths.Success || portPaths.Data == null)
                {
                    if (attempt + 1 < maxAttempts && IsWbemNotFound(portPaths))
                    {
                        await Task.Delay(120);
                        continue;
                    }
                    throw new InvalidOperationException(portPaths.Error);
                }

                var allocations = new List<PortAllocation>();
                bool transientChange = false;
                foreach (var path in portPaths.Data)
                {
                    using var port = new ManagementObject(switchObj.Scope, new ManagementPath(path), null);
                    var settings = await WmiApi.QueryRelatedAsync(
                        port, "Msvm_EthernetPortAllocationSettingData",
                        p => new PortAllocation(p.Path.Path, DeterminePortType(p),
                            p["HostResource"] as string[] ?? [], p["ElementName"]?.ToString() ?? string.Empty),
                        "Msvm_ElementSettingData");
                    if (attempt + 1 < maxAttempts && (IsWbemNotFound(settings) || (settings.Success && (settings.Data == null || settings.Data.Count == 0))))
                    {
                        // 并发拆线时端口或关联设置可能正处于销毁窗口，短暂等待后重新枚举该交换机端口。
                        transientChange = true;
                        break;
                    }
                    if (!settings.Success || settings.Data == null || settings.Data.Count == 0)
                        throw new SwitchPortReadException($"Cannot read switch port allocation: {path}. {settings.Error}");
                    allocations.AddRange(settings.Data);
                }

                if (!transientChange)
                    return allocations;

                await Task.Delay(120);
            }

            throw new SwitchPortReadException($"Cannot read switch port allocations: {switchObj.Path.Path}");
        }

        private static async Task RemoveInternalPortsAsync(ManagementObject switchObj, ManagementScope ms)
        {
            var ports = await GetPortAllocationsAsync(switchObj);
            var internalPortPaths = ports.Where(p => p.Kind == PortConnectionKind.Internal).Select(p => p.Path).ToArray();
            if (internalPortPaths.Length == 0) return;

            var removeResult = await WmiApi.InvokeAsync(
                "SELECT * FROM Msvm_VirtualEthernetSwitchManagementService",
                "RemoveResourceSettings",
                p => p["ResourceSettings"] = internalPortPaths,
                WmiScope.HyperV);
            RequireSuccess(removeResult);
        }

        internal static bool IsRecoverableExternalUnbindFailure(ApiResponse result)
        {
            if (result.Success || result.ErrorKind != ApiErrorKind.OperationFailed || result.ErrorSource != ApiErrorSource.Wmi)
                return false;
            if (result.Code is 32768 or 32773)
                return true;
            string message = result.Error ?? string.Empty;
            return message.Contains("0x80071A2D", StringComparison.OrdinalIgnoreCase)
                || message.Contains("0x80070057", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool AreSwitchBindingsConfirmedDisabled(
            IEnumerable<(string InstanceId, string ComponentId, bool Enabled)> bindings,
            IReadOnlySet<Guid> adapterIds)
        {
            if (adapterIds.Count == 0) return false;
            var seen = new HashSet<Guid>();
            foreach (var (instanceId, componentId, enabled) in bindings)
            {
                if (!string.Equals(componentId, "vms_pp", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(componentId, "ms_implat", StringComparison.OrdinalIgnoreCase))
                    continue;
                int sep = instanceId.IndexOf("::", StringComparison.Ordinal);
                if (sep <= 0) continue;
                if (!Guid.TryParse(instanceId[..sep], out var id) || !adapterIds.Contains(id))
                    continue;
                if (enabled) return false;
                seen.Add(id);
            }
            return seen.Count == adapterIds.Count;
        }

        internal static async Task<bool> PollExternalUnbindSettledAsync(
            Func<Task<(bool PortRemoved, bool AdapterUnbound)>> probeAsync,
            Func<Task> delayAsync,
            int maxAttempts = 20,
            int maxPortPresentChecks = 3,
            int requiredConsecutiveClean = 2)
        {
            int portPresentChecks = 0;
            int consecutiveClean = 0;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                var (portRemoved, adapterUnbound) = await probeAsync().ConfigureAwait(false);
                if (!portRemoved)
                {
                    consecutiveClean = 0;
                    if (++portPresentChecks >= maxPortPresentChecks)
                        return false;
                }
                else
                {
                    portPresentChecks = 0;
                    if (adapterUnbound)
                    {
                        if (++consecutiveClean >= requiredConsecutiveClean)
                            return true;
                    }
                    else
                    {
                        consecutiveClean = 0;
                    }
                }

                if (attempt + 1 < maxAttempts)
                    await delayAsync().ConfigureAwait(false);
            }
            return false;
        }

        private static async Task<bool> AreExternalPortsUnboundInWmiAsync(IReadOnlyList<string> hostResourcePaths)
        {
            if (hostResourcePaths.Count == 0) return false;
            var byClass = new Dictionary<string, HashSet<Guid>>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in hostResourcePaths)
            {
                if (!TryExtractExternalPortId(path, out var adapterId)) return false;
                string className = new ManagementPath(path).ClassName;
                if (!byClass.TryGetValue(className, out var ids))
                    byClass[className] = ids = [];
                ids.Add(adapterId);
            }

            foreach (var (className, ids) in byClass)
            {
                var resp = await WmiApi.QueryAsync(
                    $"SELECT DeviceID, IsBound FROM {className}",
                    p => (Id: ParsePortId(p["DeviceID"]?.ToString()), Bound: Convert.ToBoolean(p["IsBound"] ?? true)),
                    WmiScope.HyperV);
                if (!resp.Success || resp.Data == null) return false;
                foreach (var id in ids)
                {
                    var matches = resp.Data.Where(x => x.Id == id).ToArray();
                    if (matches.Length != 1 || matches[0].Bound) return false;
                }
            }
            return true;
        }

        private static async Task<bool> AreHostSwitchBindingsDisabledAsync(IReadOnlySet<Guid> adapterIds)
        {
            if (adapterIds.Count == 0) return false;
            var resp = await WmiApi.QueryCimAsync(
                "SELECT InstanceID, ComponentID, Enabled FROM MSFT_NetAdapterBindingSettingData WHERE ComponentID = 'vms_pp' OR ComponentID = 'ms_implat'",
                p => (InstanceId: p["InstanceID"]?.ToString() ?? string.Empty,
                      ComponentId: p["ComponentID"]?.ToString() ?? string.Empty,
                      Enabled: Convert.ToBoolean(p["Enabled"] ?? true)),
                WmiScope.StdCimV2);
            if (!resp.Success || resp.Data == null) return false;
            return AreSwitchBindingsConfirmedDisabled(resp.Data, adapterIds);
        }

        private static async Task RemoveSwitchPortsAsync(ManagementObject switchObj, IReadOnlyList<PortAllocation> ports)
        {
            if (ports.Count == 0) return;
            var removeResult = await WmiApi.InvokeAsync(
                "SELECT * FROM Msvm_VirtualEthernetSwitchManagementService",
                "RemoveResourceSettings",
                p => p["ResourceSettings"] = ports.Select(x => x.Path).ToArray(),
                WmiScope.HyperV);
            if (removeResult.Success) return;

            if (IsRecoverableExternalUnbindFailure(removeResult) && ports.Any(p => p.Kind == PortConnectionKind.External))
            {
                bool removingHost = ports.Any(p => p.Kind == PortConnectionKind.Internal);
                var hostResources = ports.Where(p => p.Kind == PortConnectionKind.External).SelectMany(p => p.HostResources)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var adapterIds = new HashSet<Guid>();
                bool allParsed = hostResources.Count > 0;
                foreach (var path in hostResources)
                {
                    if (TryExtractExternalPortId(path, out var id)) adapterIds.Add(id);
                    else { allParsed = false; break; }
                }

                if (allParsed && await PollExternalUnbindSettledAsync(async () =>
                    {
                        bool portRemoved = false;
                        try
                        {
                            var currentPorts = await GetPortAllocationsAsync(switchObj);
                            if (currentPorts.Any(p => p.Kind == PortConnectionKind.External ||
                                (removingHost && p.Kind == PortConnectionKind.Internal)))
                                return (PortRemoved: false, AdapterUnbound: false);
                            portRemoved = true;
                            bool wmiUnbound = await AreExternalPortsUnboundInWmiAsync(hostResources);
                            bool bindingsDisabled = wmiUnbound && await AreHostSwitchBindingsDisabledAsync(adapterIds);
                            return (PortRemoved: true, AdapterUnbound: bindingsDisabled);
                        }
                        catch
                        {
                            return (PortRemoved: portRemoved, AdapterUnbound: false);
                        }
                    }, () => Task.Delay(350), maxAttempts: 24))
                {
                    // Wi-Fi 多路复用桥接（NdisImPlatform）解绑偶发 NetCfg 事务错误（0x80071A2D/0x80070057），
                    // 但 VMMS 已删除外部端口且系统异步完成解绑，复核干净后直接视为成功并跳过无效回滚。
                    CoreDiagnostics.Report("ExternalPortUnbindReconciled",
                        details: $"code={removeResult.Code} adapters={string.Join(",", adapterIds.Select(id => id.ToString("D")))}");
                    return;
                }
            }

            RequireSuccess(removeResult);
        }

        private static async Task EnsureInternalModeAsync(ManagementObject switchObj, ManagementScope ms)
        {
            var ports = await GetPortAllocationsAsync(switchObj);
            var externalPorts = ports.Where(p => p.Kind == PortConnectionKind.External).ToList();
            bool hasInternal = ports.Any(p => p.Kind == PortConnectionKind.Internal);

            // 先准备好缺失主机端口的配置，再修改现有上联。
            string? hostXml = null;
            string? settingPath = null;
            if (!hasInternal)
            {
                string hostSystemPath = GetHostComputerSystemPath(ms);
                if (string.IsNullOrEmpty(hostSystemPath))
                    throw new InvalidOperationException("Cannot find the host computer system.");
                settingPath = await GetSwitchSettingPathAsync(switchObj);
                hostXml = CreatePortAllocationXml(ms, [hostSystemPath], switchObj["ElementName"]?.ToString() ?? string.Empty);
            }

            if (externalPorts.Count > 0)
                await RemoveSwitchPortsAsync(switchObj, externalPorts);

            if (hostXml != null)
            {
                var addResult = await WmiApi.InvokeAsync(
                    "SELECT * FROM Msvm_VirtualEthernetSwitchManagementService",
                    "AddResourceSettings",
                    p =>
                    {
                        p["AffectedConfiguration"] = settingPath;
                        p["ResourceSettings"] = new string[] { hostXml };
                    },
                    WmiScope.HyperV);
                RequireSuccess(addResult);
            }

            var actualPorts = await GetPortAllocationsAsync(switchObj);
            if (actualPorts.Any(p => p.Kind == PortConnectionKind.External) ||
                !actualPorts.Any(p => p.Kind == PortConnectionKind.Internal))
                throw new InvalidOperationException("Switch port configuration did not match the requested internal configuration.");
        }

        private static async Task<HashSet<Guid>> GetHostConnectionIdsAsync(Guid switchId)
        {
            var scope = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
            int maxAttempts = IsConfigurationInProgress ? 16 : 4;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                // 沿实际连接关系定位宿主 vNIC，不使用可重名或独立改名的 ElementName。
                var endpoints = await WmiApi.QueryAsync(
                    $"SELECT * FROM Msvm_LANEndpoint WHERE SystemCreationClassName = 'Msvm_VirtualEthernetSwitch' AND SystemName = '{switchId:D}'",
                    p => p.Path.Path, WmiScope.HyperV);
                RequireSuccess(endpoints);
                var ids = new HashSet<Guid>();
                bool transientChange = false;
                foreach (string endpointPath in endpoints.Data ?? [])
                {
                    using var endpoint = new ManagementObject(scope, new ManagementPath(endpointPath), null);
                    var peers = await WmiApi.QueryRelatedAsync(endpoint, "Msvm_LANEndpoint", p => p.Path.Path, "Msvm_ActiveConnection");
                    if (attempt + 1 < maxAttempts && IsWbemNotFound(peers))
                    {
                        transientChange = true;
                        break;
                    }
                    RequireSuccess(peers);
                    foreach (string peerPath in peers.Data ?? [])
                    {
                        using var peer = new ManagementObject(scope, new ManagementPath(peerPath), null);
                        var ports = await WmiApi.QueryRelatedAsync(peer, "Msvm_InternalEthernetPort",
                            p => Guid.Parse(p.Required<string>("DeviceID").Replace("Microsoft:", "", StringComparison.OrdinalIgnoreCase)),
                            "Msvm_EthernetDeviceSAPImplementation");
                        if (attempt + 1 < maxAttempts && IsWbemNotFound(ports))
                        {
                            transientChange = true;
                            break;
                        }
                        RequireSuccess(ports);
                        ids.UnionWith(ports.Data ?? []);
                    }
                    if (transientChange) break;
                }
                if (!transientChange)
                    return ids;

                await Task.Delay(120);
            }

            return [];
        }

        private static async Task<Guid> GetHostConnectionIdAsync(Guid switchId)
        {
            var ids = await GetHostConnectionIdsAsync(switchId);
            if (ids.Count > 1) throw new CoreOperationException(ApiResponse.Fail(
                SR.Switch_MultipleAdaptersRequireSelection, kind: ApiErrorKind.AmbiguousTarget));
            return ids.SingleOrDefault();
        }

        private static string GetHostComputerSystemPath(ManagementScope ms)
        {
            string hostName = WmiApi.Escape(System.Environment.MachineName);
            using var searcher = new ManagementObjectSearcher(ms,
                new ObjectQuery($"SELECT * FROM Msvm_ComputerSystem WHERE Name = '{hostName}'"));
            using var col = searcher.Get();
            var host = col.Cast<ManagementObject>().FirstOrDefault();
            return host?.Path.Path ?? string.Empty;
        }

        // ══════════════════════════════════════════════════════════════════
        //  GetFullSwitchNetworkStateAsync — WmiApi + CimApi
        // ══════════════════════════════════════════════════════════════════
        /// <summary>读取接入指定交换机的宿主和虚拟机网卡。</summary>
        /// <returns>已读取的端点列表；部分查询错误会被省略或转为空列表。</returns>
        /// <param name="switchName">交换机显示名称；重名时使用查询首项。</param>
        /// <remarks>每个端点返回稳定身份、实际接通状态、MAC 与地址列表。</remarks>
        public static async Task<List<SwitchEndpointInfo>> GetFullSwitchNetworkStateAsync(string switchName)
        {
            var allAdapters = new List<SwitchEndpointInfo>();
            try
            {

                // 找到 Switch 对象路径，用于过滤端口
                string safe = WmiApi.Escape(switchName);
                var switchResp = await WmiApi.QueryAsync(
                    $"SELECT Name FROM Msvm_VirtualEthernetSwitch WHERE ElementName = '{safe}'",
                    obj => obj["Name"]?.ToString(), WmiScope.HyperV);
                if (!Guid.TryParse(switchResp.Data?.FirstOrDefault(), out var switchGuid)) return allAdapters;

                var vmAdapters = await GetVmAdaptersOnSwitchAsync(switchGuid);
                allAdapters.AddRange(vmAdapters);

                // 查 ManagementOS 的 Internal 端口
                var hostIds = await GetHostConnectionIdsAsync(switchGuid);
                if (hostIds.Count == 0) return allAdapters;
                foreach (var port in ProjectHostPorts(hostIds, await ReadHostInterfacesAsync()))
                    allAdapters.Add(new() { IsManagementOs = true, ConnectionId = port.ConnectionId, SwitchId = switchGuid,
                        Name = port.Name, MacAddress = port.MacAddress ?? "", IsConnected = port.LinkUp,
                        IpAddress = port.Ipv4Addresses.FirstOrDefault() ?? "", IpAddresses = [.. port.Ipv4Addresses, .. port.Ipv6Addresses] });

                return allAdapters;
            }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("SwitchStateReadFailed", error: ex);
                return allAdapters;
            }
        }
    }
}
