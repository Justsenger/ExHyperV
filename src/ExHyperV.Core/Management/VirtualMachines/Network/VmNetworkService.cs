using ExHyperV.Models;
using ExHyperV.Tools;
using System.Management;

namespace ExHyperV.Services;

/// <summary>安全和卸载设置的组合写入结果，分别保留两步是否成功。</summary>
/// <param name="Success">该项操作是否完整成功；部分完成信息由同一结果中的其他字段表达。</param>
/// <param name="Message">供调用方展示的本地化结果或确认说明。</param>
/// <param name="SecurityApplied">安全设置步骤是否已经成功写入。</param>
/// <param name="OffloadApplied">卸载设置步骤是否已经成功写入。</param>
public sealed record VmNetworkSettingsApplyResult(bool Success, string Message, bool SecurityApplied, bool OffloadApplied)
{
    /// <summary>主失败的类别、来源和原始码；成功时为 null。</summary>
    public ApiFailure? Failure { get; init; }
    /// <summary>安全步骤的执行状态及错误；未选择或前置校验未通过时为 NotStarted。</summary>
    public OperationStepResult Security { get; init; } = new("Security", SecurityApplied ? OperationStepState.Succeeded : OperationStepState.NotStarted);
    /// <summary>卸载步骤的执行状态及错误；安全步骤失败或未选择时为 NotStarted。</summary>
    public OperationStepResult Offload { get; init; } = new("Offload", OffloadApplied ? OperationStepState.Succeeded : OperationStepState.NotStarted);
}

/// <summary>读取网卡和交换机，配置连接、MAC、VLAN、带宽、安全及卸载能力。</summary>
public static partial class VmNetworkService
{

    internal static async Task<List<VmNetworkAdapter>> GetNetworkAdaptersAsync(string vmName)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        if (!identity.HasData) throw new InvalidOperationException(identity.Error);
        var response = await GetNetworkAdaptersAsync(identity.Data);
        if (!response.HasData) throw new InvalidOperationException(response.Error);
        return response.Data;
    }


    internal static async Task<(bool Success, string Message)> AddNetworkAdapterAsync(string vmName)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        if (!identity.HasData) return (false, identity.Error);
        var result = await AddNetworkAdapterAsync(identity.Data);
        return (result.Success, string.Join(" ", new[] { result.Error, result.CleanupError }.Where(x => !string.IsNullOrWhiteSpace(x))));
    }

    internal static async Task<(bool Success, string Message)> AddNetworkAdapterAsync(
        string vmName, Guid? switchId, bool isConnected = true, string? staticMacAddress = null, bool isLegacy = false)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        if (!identity.HasData) return (false, identity.Error);
        var result = await AddNetworkAdapterAsync(identity.Data, switchId, isConnected, staticMacAddress, isLegacy);
        return (result.Success, string.Join(" ", new[] { result.Error, result.CleanupError }.Where(x => !string.IsNullOrWhiteSpace(x))));
    }


    internal static async Task<(bool Success, string Message)> RemoveNetworkAdapterAsync(string vmName, VmNetworkAdapter adapter)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        if (!identity.HasData) return (false, identity.Error);
        return await ToLegacyAsync(RemoveNetworkAdapterAsync(identity.Data, adapter));
    }


    internal static async Task<(bool Success, string Message)> RemoveNetworkAdapterAsync(string vmName, string id)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        if (!identity.HasData) return (false, identity.Error);
        return await ToLegacyAsync(RemoveNetworkAdapterAsync(identity.Data, id));
    }


    internal static async Task<(bool Success, string Message)> UpdateConnectionAsync(string vmName, VmNetworkAdapter adapter)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        if (!identity.HasData) return (false, identity.Error);
        return await ToLegacyAsync(UpdateConnectionAsync(identity.Data, adapter, adapter.SwitchId));
    }


    internal static async Task<(bool Success, string Message)> SetMacAddressAsync(string vmName, VmNetworkAdapter adapter, string newMac)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        if (!identity.HasData) return (false, identity.Error);
        return await ToLegacyAsync(SetMacAddressAsync(identity.Data, adapter, newMac));
    }


    internal static async Task<(bool Success, string Message)> ApplyVlanSettingsAsync(string vmName, VmNetworkAdapter adapter, IReadOnlyCollection<string> changedProperties)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        if (!identity.HasData) return (false, identity.Error);
        return await ToLegacyAsync(ApplyVlanSettingsAsync(identity.Data, adapter, changedProperties));
    }


    internal static async Task<(bool Success, string Message)> ApplyBandwidthSettingsAsync(string vmName, VmNetworkAdapter adapter, IReadOnlyCollection<string> changedProperties)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        if (!identity.HasData) return (false, identity.Error);
        return await ToLegacyAsync(ApplyBandwidthSettingsAsync(identity.Data, adapter, changedProperties));
    }


    internal static async Task<(bool Success, string Message)> ApplySecuritySettingsAsync(string vmName, VmNetworkAdapter adapter, IReadOnlyCollection<string> changedProperties)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        if (!identity.HasData) return (false, identity.Error);
        return await ToLegacyAsync(ApplySecuritySettingsAsync(identity.Data, adapter, changedProperties));
    }


    internal static async Task<(bool Success, string Message)> ApplyOffloadSettingsAsync(string vmName, VmNetworkAdapter adapter, IReadOnlyCollection<string> changedProperties)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        if (!identity.HasData) return (false, identity.Error);
        return await ToLegacyAsync(ApplyOffloadSettingsAsync(identity.Data, adapter, changedProperties));
    }


    internal static async Task<(bool Success, string Message)> ApplySecurityAndOffloadSettingsAsync(string vmName, VmNetworkAdapter adapter, IReadOnlyCollection<string> changedProperties)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        if (!identity.HasData) return (false, identity.Error);
        return await ToLegacyAsync(ApplySecurityAndOffloadSettingsAsync(identity.Data, adapter, changedProperties));
    }


    internal static async Task<VmNetworkSettingsApplyResult> ApplySecurityAndOffloadSettingsWithResultAsync(string vmName, VmNetworkAdapter adapter, IReadOnlyCollection<string> changedProperties)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        if (!identity.HasData) throw new InvalidOperationException(identity.Error);
        return await ApplySecurityAndOffloadSettingsWithResultAsync(identity.Data, adapter, changedProperties);
    }

    private const string ServiceWql = "SELECT * FROM Msvm_VirtualSystemManagementService";

    // ── 查询 ──────────────────────────────────────────────────────

    /// <summary>读取网卡、交换机连接及可用的 VLAN、带宽、安全和卸载设置。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <returns>成功时包含网卡列表，可为空，虚拟机不存在或任一必要查询失败时返回失败，不用空集合代替错误。</returns>
    /// <remarks>当前连接没有某类可选功能设置时保留模型默认值；读取这些设置发生错误时仍返回失败。</remarks>
    public static Task<ApiResponse<List<VmNetworkAdapter>>> GetNetworkAdaptersAsync(Guid vmId) =>
        GetNetworkAdaptersAsync(vmId, includeDynamicIps: true);

    internal static Task<ApiResponse<List<VmNetworkAdapter>>> GetNetworkAdaptersAsync(Guid vmId, bool includeDynamicIps) => Task.Run(async () =>
    {
        try
        {
            if (vmId == Guid.Empty)
                return ApiResponse<List<VmNetworkAdapter>>.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
            var vm = await WmiApi.QueryFirstAsync(
                $"SELECT Name FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(vmId)}",
                obj => obj["Name"]?.ToString());
            if (!vm.Success) return QueryFailure<List<VmNetworkAdapter>, string?>(vm);
            if (!vm.HasData)
                return ApiResponse<List<VmNetworkAdapter>>.Fail(SR.Error_Net_VmNotFound, kind: ApiErrorKind.NotFound);

            var portsTask = QueryPortsAsync("Msvm_SyntheticEthernetPortSettingData", vmId);
            var emulatedPortsTask = QueryPortsAsync("Msvm_EmulatedEthernetPortSettingData", vmId);
            var allocationsTask = WmiApi.QueryAsync(
                $"SELECT EnabledState, InstanceID, HostResource, Parent FROM Msvm_EthernetPortAllocationSettingData WHERE InstanceID LIKE 'Microsoft:{vmId:D}%'",
                obj => new NetworkAllocationSnapshot(obj["InstanceID"]?.ToString() ?? string.Empty, obj["Parent"]?.ToString(),
                    ConnectionEnabled(obj["EnabledState"]?.ToString(), obj["HostResource"] as string[]), obj["HostResource"] as string[] ?? []));
            await Task.WhenAll(portsTask, emulatedPortsTask, allocationsTask);
            var ports = await portsTask;
            var emulated = await emulatedPortsTask;
            var allocations = await allocationsTask;
            if (!ports.Success) return QueryFailure<List<VmNetworkAdapter>, List<NetworkPortSnapshot>>(ports);
            if (!emulated.Success) return QueryFailure<List<VmNetworkAdapter>, List<NetworkPortSnapshot>>(emulated);
            if (!allocations.Success) return QueryFailure<List<VmNetworkAdapter>, List<NetworkAllocationSnapshot>>(allocations);

            var adapters = new List<VmNetworkAdapter>();
            foreach (var port in (ports.Data ?? []).Concat(emulated.Data ?? []))
            {
                if (string.IsNullOrEmpty(port.Id))
                    return ApiResponse<List<VmNetworkAdapter>>.Fail(SR.Network_AdapterQueryIdentityInvalid, kind: ApiErrorKind.OperationFailed);
                var adapter = new VmNetworkAdapter
                {
                    Id = port.Id, Name = port.Name, MacAddress = MacAddress.Format(port.Address),
                    HasReportedMac = !string.IsNullOrWhiteSpace(port.Address),
                    IsStaticMac = port.IsStaticMac, IsLegacy = port.Id.Split('\\').Length >= 3,
                    VlanMode = VlanOperationMode.Off
                };
                var allocation = allocations.Data?.FirstOrDefault(a =>
                    !string.IsNullOrWhiteSpace(a.Parent) ? VmNetworkAdapterCreation.SamePath(a.Parent, port.Path)
                        : a.Id.StartsWith(port.Id + "\\", StringComparison.OrdinalIgnoreCase));
                if (allocation != null)
                {
                    adapter.IsConnected = allocation.IsConnected;
                    Task<ApiResponse<string?>>? switchNameTask = null;
                    if (allocation.HostResources.Length > 0)
                    {
                        adapter.SwitchId = TargetSwitchId(allocation.HostResources[0]);
                        switchNameTask = GetSwitchNameByGuidAsync(adapter.SwitchId?.ToString("D"));
                    }
                    string safeId = allocation.Id.Replace(@"\", @"\\").Replace("'", "\\'");
                    string relPath = $"Msvm_EthernetPortAllocationSettingData.InstanceID=\"{safeId}\"";
                    var featuresTask = WmiApi.QueryAsync(
                        $"ASSOCIATORS OF {{{relPath}}} WHERE AssocClass = Msvm_EthernetPortSettingDataComponent ResultClass = Msvm_EthernetSwitchPortFeatureSettingData",
                        feature => { ParseFeatureSettings(adapter, feature); return true; });
                    if (switchNameTask != null)
                    {
                        await Task.WhenAll(switchNameTask, featuresTask);
                        var switchName = await switchNameTask;
                        if (!switchName.Success) return QueryFailure<List<VmNetworkAdapter>, string?>(switchName);
                        adapter.SwitchIdentity = switchName.Data ?? string.Empty;
                    }
                    var features = await featuresTask;
                    if (!features.Success) return QueryFailure<List<VmNetworkAdapter>, List<bool>>(features);
                }
                else
                {
                    adapter.IsConnected = false;
                    adapter.SwitchIdentity = string.Empty;
                }
                adapters.Add(adapter);
            }
            if (includeDynamicIps)
            {
                var addresses = await FillDynamicIpsCoreAsync(vmId, adapters, validateOwnership: false);
                if (!addresses.Success) CoreDiagnostics.Report("AdapterAddressLookupFailed", errorKind: addresses.ErrorKind, errorSource: addresses.ErrorSource,
                    errorCode: addresses.Code, diagnostic: addresses.DiagnosticCode);
            }
            return ApiResponse<List<VmNetworkAdapter>>.Ok(adapters);
        }
        catch (Exception ex)
        {
            return ApiResponse<List<VmNetworkAdapter>>.Fail(ex.Message, exception: ex, kind: ApiErrorKind.OperationFailed);
        }
    });

    private sealed record NetworkPortSnapshot(string Id, string Path, string Name, string? Address, bool IsStaticMac);
    internal static Guid? TargetSwitchId(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.Contains("Msvm_VirtualEthernetSwitch.", StringComparison.OrdinalIgnoreCase)) return null;
        var key = System.Text.RegularExpressions.Regex.Match(path, @"[.,]\s*Name\s*=\s*""([^""]+)""",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return Guid.TryParse(key.Groups[1].Value, out var id) ? id : null;
    }

    internal static bool ConnectionEnabled(string? enabledState, string[]? targets) =>
        enabledState == "2" && targets?.Any(path => !string.IsNullOrWhiteSpace(path)) == true;

    private sealed record NetworkAllocationSnapshot(string Id, string? Parent, bool IsConnected, string[] HostResources);

    private static Task<ApiResponse<List<NetworkPortSnapshot>>> QueryPortsAsync(string className, Guid vmId) =>
        WmiApi.QueryAsync($"SELECT * FROM {className} WHERE InstanceID LIKE 'Microsoft:{vmId:D}%'",
            obj => new NetworkPortSnapshot(obj["InstanceID"]?.ToString() ?? string.Empty, obj.Path.Path,
                obj["ElementName"]?.ToString() ?? SR.Common_NoName,
                obj["Address"]?.ToString(), obj.TryGet<bool>("StaticMacAddress") ?? false));

    private static ApiResponse<TResult> QueryFailure<TResult, TSource>(ApiResponse<TSource> response) =>
        ApiResponse<TResult>.FromFailure(response);

    /// <summary>读取当前宿主可用虚拟交换机的 GUID 和显示名称。</summary>
    /// <returns>以 GUID 为键、名称为值的只读字典；允许重名，空字典表示没有交换机。</returns>
    public static async Task<ApiResponse<IReadOnlyDictionary<Guid, string>>> GetAvailableSwitchesAsync()
    {
        var response = await WmiApi.QueryAsync("SELECT Name, ElementName FROM Msvm_VirtualEthernetSwitch",
            obj => (Id: obj["Name"]?.ToString(), Name: obj["ElementName"]?.ToString() ?? ""));
        if (!response.Success) return QueryFailure<IReadOnlyDictionary<Guid, string>, List<(string? Id, string Name)>>(response);
        return CreateSwitchCatalog(response.Data ?? []);
    }

    internal static ApiResponse<IReadOnlyDictionary<Guid, string>> CreateSwitchCatalog(IEnumerable<(string? Id, string Name)> rows)
    {
        var result = new Dictionary<Guid, string>();
        foreach (var row in rows)
            if (!Guid.TryParse(row.Id, out var id) || id == Guid.Empty || !result.TryAdd(id, row.Name))
                return ApiResponse<IReadOnlyDictionary<Guid, string>>.Fail(SR.Network_SwitchQueryIdentityInvalid, kind: ApiErrorKind.OperationFailed);
        return ApiResponse<IReadOnlyDictionary<Guid, string>>.Ok(new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, string>(result));
    }

    // An absent row or unreadable property means unknown. Only a reported zero rules out SR-IOV.
    /// <summary>返回宿主已报告的交换机 SR-IOV 容量，缺少的条目表示容量未知。</summary>
    /// <returns>按交换机 GUID 索引的 VF 容量。未返回条目的容量未知。</returns>
    public static async Task<IReadOnlyDictionary<Guid, uint>> GetSwitchIovCapacitiesAsync()
    {
        var result = await WmiApi.QueryAsync("SELECT SystemName, IovVfCapacity FROM Msvm_EthernetSwitchHardwareOffloadData",
            obj => (Id: obj["SystemName"]?.ToString(), Capacity: obj.TryGet<uint>("IovVfCapacity")));
        var capacities = new Dictionary<Guid, uint>();
        foreach (var row in result.Data ?? [])
            if (row.Capacity is uint capacity && Guid.TryParse(row.Id, out var id))
                capacities[id] = capacity;
        return capacities;
    }

    /// <summary>按网卡补全来宾 IPv4 和 IPv6，宿主嗅探到的 IPv4 优先。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <param name="adapters">该虚拟机查询返回的网卡对象集合。</param>
    /// <returns>全部解析完成时成功；失败时返回原因，已更新的地址保留。</returns>
    public static Task<ApiResponse> FillDynamicIpsAsync(Guid vmId, IEnumerable<VmNetworkAdapter> adapters) =>
        FillDynamicIpsCoreAsync(vmId, adapters, validateOwnership: true);

    private static async Task<ApiResponse> FillDynamicIpsCoreAsync(Guid vmId, IEnumerable<VmNetworkAdapter> adapters, bool validateOwnership)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        if (vmId == Guid.Empty) return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
        var list = adapters as IReadOnlyList<VmNetworkAdapter> ?? adapters.ToList();
        if (list.Count == 0) return ApiResponse.Ok();
        var results = await Task.WhenAll(list.Select(async adapter =>
        {
            try { return await ReadAdapterIpsAsync(vmId, adapter, validateOwnership); }
            catch (Exception ex) { return ApiResponse.Fail(ex.Message, exception: ex, kind: ApiErrorKind.OperationFailed); }
        }));
        return results.FirstOrDefault(r => !r.Success) ?? ApiResponse.Ok();
    }

    private static async Task<ApiResponse> ReadAdapterIpsAsync(Guid vmId, VmNetworkAdapter adapter, bool validateOwnership)
    {
        ApiResponse? guestError = null;
        if (validateOwnership)
        {
            var ownership = await ValidateAdapterOwnershipAsync(vmId, adapter.Id);
            if (!ownership.Success) return ownership;
        }
        var reported = adapter.IpAddresses ?? [];
        if (reported.Count == 0)
        {
            string path = $"{PortSettingClass(adapter.Id)}.InstanceID=\"{WmiApi.Escape(adapter.Id)}\"";
            var guest = await WmiApi.QueryAsync(
                $"ASSOCIATORS OF {{{path}}} WHERE AssocClass=Msvm_SettingDataComponent ResultClass=Msvm_GuestNetworkAdapterConfiguration",
                obj => obj["IPAddresses"] as string[] ?? []);
            if (!guest.Success) guestError ??= Failure(guest);
            else reported = (guest.Data ?? []).SelectMany(addresses => addresses).ToList();
        }
        var resolution = VmIpService.ResolveAdapterAddresses(adapter.HasReportedMac ? adapter.MacAddress : null, reported);
        adapter.IpAddresses = resolution.Addresses;
        foreach (string address in reported)
            if (System.Net.IPAddress.TryParse(address, out var ip) && !adapter.IpAddresses.Contains(ip.ToString())) adapter.IpAddresses.Add(ip.ToString());
        if (!resolution.RequiresLookup) return guestError ?? ApiResponse.Ok();
        var lookup = await VmIpService.LookupAsync(vmId, adapter.MacAddress);
        if (!lookup.Success) return Failure(lookup);
        if (lookup.HasData)
            adapter.IpAddresses = adapter.IpAddresses.Concat(lookup.Data.Where(ip => ip.Association == VmIpAddressAssociation.MacAddress ||
                ip.Association == VmIpAddressAssociation.GuestAdapter && string.Equals(ip.AdapterId, adapter.Id, StringComparison.OrdinalIgnoreCase))
                .Select(ip => ip.Address)).Distinct().ToList();
        return guestError ?? ApiResponse.Ok();
    }

    // ── 网卡生命周期 ──────────────────────────────────────────────

    /// <summary>为虚拟机添加标准网卡并初始化连接资源；确认失败时自动撤销本次创建。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <returns>分别报告实际网卡状态、初始化结果、原始错误及撤销错误；失败后应刷新实际列表。</returns>
    /// <remarks>结果或资源归属待确认时保留现场。撤销前核对配置与附属资源；最终核对和提交之间仍可能发生外部修改。</remarks>
    /// <editentry label="添加网卡" category="网络"/>
    public static Task<VmNetworkAdapterCreationResult> AddNetworkAdapterAsync(Guid vmId) =>
        Task.Run(() => CreateNetworkAdapterAsync(vmId));

    /// <summary>为虚拟机添加标准网卡或旧版网卡，并按指定交换机及静态 MAC 初始化连接资源；确认失败时自动撤销本次创建。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <param name="switchId">要连接的虚拟交换机 GUID；<paramref name="isConnected"/> 为 <c>true</c> 时必须提供有效交换机。</param>
    /// <param name="isConnected">是否在创建连接资源时接通虚拟交换机；为 <c>false</c> 时保持未连接状态。</param>
    /// <param name="staticMacAddress">可选的静态 MAC 地址字符串，仅在虚拟机未运行时可写入；为 <c>null</c> 或空白时由系统动态分配。</param>
    /// <param name="isLegacy">为 <c>true</c> 时创建旧版网卡（仅用于第 1 代虚拟机跑老旧系统或传统 BIOS PXE 引导，需关机添加，且不支持硬件加速）；为 <c>false</c> 时创建标准网卡。</param>
    /// <returns>分别报告实际网卡状态、初始化结果、原始错误及撤销错误；失败后应刷新实际列表。</returns>
    /// <remarks>交换机存在性、网卡类型代数限制、MAC 地址格式及电源状态均在首次写入前完成校验。结果或资源归属待确认时保留现场。</remarks>
    public static Task<VmNetworkAdapterCreationResult> AddNetworkAdapterAsync(
        Guid vmId, Guid? switchId, bool isConnected = true, string? staticMacAddress = null, bool isLegacy = false) =>
        Task.Run(() => CreateNetworkAdapterAsync(vmId, switchId, isConnected, staticMacAddress, isLegacy, applyConnectionOptions: true));

    /// <summary>移除查询返回的虚拟机网卡及其连接资源，执行前核对网卡属于指定虚拟机。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <param name="adapter">GetNetworkAdaptersAsync 返回的目标网卡。</param>
    /// <returns>Success 表示移除成功，Error 为结果说明。</returns>
    /// <editentry label="移除网卡" category="网络"/>
    public static Task<ApiResponse> RemoveNetworkAdapterAsync(Guid vmId, VmNetworkAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        return RemoveNetworkAdapterAsync(vmId, adapter.Id);
    }

    /// <summary>评估为虚拟机添加网络适配器的修改条件。</summary>
    /// <param name="generation">查询得到的虚拟机代数，1 或 2。</param>
    /// <param name="isLegacy">是否为旧版仿真网卡。</param>
    /// <param name="hasStaticMac">是否在添加时指定静态 MAC 地址。</param>
    /// <param name="state">查询得到的虚拟机电源状态。</param>
    /// <returns>是否允许添加网卡、原因及需要的电源状态。</returns>
    public static VmModificationCondition GetAddAdapterModificationCondition(
        int generation,
        bool isLegacy,
        bool hasStaticMac,
        VmState state)
    {
        if (isLegacy)
        {
            if (generation == 2)
                return VmModificationCondition.Unsupported(SR.Network_Gen2LegacyAdapterUnsupported, ConditionReasonCode.RequiresGeneration1);
            if (generation != 1)
                return VmModificationCondition.Unsupported(SR.Network_Gen1UnconfirmedForLegacyAdapter, ConditionReasonCode.RequiresGeneration1);
            return VmModificationCondition.PoweredOff(state);
        }
        if (generation is not (1 or 2))
            return VmModificationCondition.Unsupported(SR.Storage_VmGenerationUnconfirmed);
        if (hasStaticMac || generation == 1)
            return VmModificationCondition.PoweredOff(state);
        return VmModificationCondition.PoweredOffOrRunning(state);
    }

    /// <summary>评估移除虚拟机网络适配器的修改条件。</summary>
    /// <param name="generation">查询得到的虚拟机代数，1 或 2。</param>
    /// <param name="isLegacy">目标网卡是否为旧版仿真网卡。</param>
    /// <param name="state">查询得到的虚拟机电源状态。</param>
    /// <returns>是否允许移除网卡、原因及需要的电源状态。</returns>
    public static VmModificationCondition GetRemoveAdapterModificationCondition(
        int generation,
        bool isLegacy,
        VmState state)
    {
        if (isLegacy)
        {
            if (generation == 2)
                return VmModificationCondition.Unsupported(SR.Network_Gen2LegacyAdapterUnsupported, ConditionReasonCode.RequiresGeneration1);
            if (generation != 1)
                return VmModificationCondition.Unsupported(SR.Network_Gen1UnconfirmedForLegacyAdapter, ConditionReasonCode.RequiresGeneration1);
            return VmModificationCondition.PoweredOff(state);
        }
        if (generation is not (1 or 2))
            return VmModificationCondition.Unsupported(SR.Storage_VmGenerationUnconfirmed);
        if (generation == 1)
            return VmModificationCondition.PoweredOff(state);
        return VmModificationCondition.PoweredOffOrRunning(state);
    }

    /// <summary>评估网卡 VLAN、带宽、安全或硬件卸载策略字段的修改条件。</summary>
    /// <param name="isLegacy">目标网卡是否为旧版仿真网卡。</param>
    /// <param name="propertyName">要修改的 VmNetworkAdapter 策略属性名。</param>
    /// <param name="state">查询得到的虚拟机电源状态。</param>
    /// <returns>旧版网卡不支持硬件卸载与组队，其余受支持策略仅允许在关机或运行状态下修改。</returns>
    public static VmModificationCondition GetFeatureModificationCondition(
        bool isLegacy,
        string propertyName,
        VmState state)
    {
        bool isOffload = OffloadFields.Contains(propertyName, StringComparer.Ordinal);
        bool isSecurity = SecurityFields.Contains(propertyName, StringComparer.Ordinal);
        bool isVlan = VlanFields.Contains(propertyName, StringComparer.Ordinal);
        bool isBandwidth = BandwidthFields.Contains(propertyName, StringComparer.Ordinal);
        if (!isOffload && !isSecurity && !isVlan && !isBandwidth)
            return VmModificationCondition.Denied(SR.Network_AdapterSettingCategoryUnsupported, ApiErrorKind.InvalidArgument, ConditionReasonCode.UnknownSetting);
        if (isLegacy && (isOffload || propertyName == nameof(VmNetworkAdapter.TeamingAllowed)))
            return VmModificationCondition.Unsupported(SR.Network_AdapterSettingCategoryUnsupported);
        return VmModificationCondition.PoweredOffOrRunning(state);
    }

    internal static Task<ApiResponse> RemoveNetworkAdapterAsync(Guid vmId, string id)
    {
        if (vmId == Guid.Empty)
            return Task.FromResult(ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument));
        if (string.IsNullOrWhiteSpace(id))
            return Task.FromResult(ApiResponse.Fail(SR.Network_QueriedAdapterRequired, kind: ApiErrorKind.InvalidArgument));

        return VmSettingsWriteLock.RunAsync(vmId, async () =>
        {
            var ownership = await ValidateAdapterOwnershipAsync(vmId, id);
            if (!ownership.Success) return ownership;

            var vmState = await VmConfigurationState.ReadAsync(vmId).ConfigureAwait(false);
            if (!vmState.HasData)
                return vmState.Success
                    ? ApiResponse.Fail(SR.Error_Net_VmNotFound, kind: ApiErrorKind.NotFound)
                    : ApiResponse.FromFailure(vmState);

            var condition = GetRemoveAdapterModificationCondition(vmState.Data.Generation, IsLegacyAdapterId(id), vmState.Data.State);
            if (!condition.CanModify) return condition.ToResponse();

            string escapedId = WmiApi.Escape(id);
            var pathResponse = await WmiApi.QueryFirstAsync(
                $"SELECT * FROM {PortSettingClass(id)} WHERE InstanceID = '{escapedId}'",
                obj => obj.Path.Path);

            if (!pathResponse.Success) return Failure(pathResponse);
            if (!pathResponse.HasData)
                return ApiResponse.Fail(SR.Error_Net_AllocNotFound, kind: ApiErrorKind.NotFound);

            return await WmiApi.InvokeAsync(
                ServiceWql,
                "RemoveResourceSettings",
                p => p["ResourceSettings"] = new string[] { pathResponse.Data! });
        });
    }

    /// <summary>按网卡连接开关及明确的交换机 GUID 更新连接，不按交换机名称重新匹配。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID；执行前核对查询所得网卡属于该虚拟机。</param>
    /// <param name="adapter">GetNetworkAdaptersAsync 返回并填入修改值的网卡；内部定位信息由 Core 保管。</param>
    /// <param name="switchId">接通时必须提供目标交换机 GUID；断开时忽略，保留原目标。可从宿主交换机查询或 adapter.SwitchId 取得。</param>
    /// <returns>Success 表示连接配置修改成功，Error 为错误或结果说明。</returns>
    public static async Task<ApiResponse> UpdateConnectionAsync(
        Guid vmId, VmNetworkAdapter adapter, Guid? switchId)
    {
        using var diagnosticScope = DiagnosticScope.Begin(vmId);
        if (diagnosticScope != null) DiagnosticScope.Target(ResourceKind.Nic, adapter?.DeviceId.ToString("D"));
        if (diagnosticScope != null) DiagnosticScope.Target(ResourceKind.Switch, switchId?.ToString("D"));
        ArgumentNullException.ThrowIfNull(adapter);
        if (vmId == Guid.Empty)
            return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
        bool isConnected = adapter.IsConnected;
        string adapterId = adapter.Id;
        if (isConnected && (switchId is null || switchId == Guid.Empty))
            return ApiResponse.Fail(SR.Network_ConnectTargetSwitchGuidRequired, kind: ApiErrorKind.InvalidArgument);
        return await VmSettingsWriteLock.RunAsync(vmId, async () =>
        {
            var ownership = await ValidateAdapterOwnershipAsync(vmId, adapterId);
            if (!ownership.Success)
                return ownership;
            string? switchPath = null;
            if (isConnected)
            {
                var selected = await WmiApi.QueryFirstAsync(
                    $"SELECT * FROM Msvm_VirtualEthernetSwitch WHERE Name = '{switchId:D}'", obj => obj.Path.Path);
                if (!selected.Success) return Failure(selected);
                if (!selected.HasData || string.IsNullOrEmpty(selected.Data))
                    return ApiResponse.Fail(SR.Network_SelectedSwitchNotFound, kind: ApiErrorKind.NotFound);
                switchPath = selected.Data;
            }

            string escapedId = WmiApi.Escape(adapterId);

            var portState = await WmiApi.QueryFirstAsync(
                $"SELECT * FROM {PortSettingClass(adapterId)} WHERE InstanceID = '{escapedId}'",
                port =>
                {
                    using var allocation = port.GetRelated("Msvm_EthernetPortAllocationSettingData")
                        .Cast<ManagementObject>().FirstOrDefault();
                    if (allocation == null) return (PortPath: port.Path.Path, AllocXml: (string?)null);

                    allocation["EnabledState"] = (ushort)(isConnected ? 2 : 3);

                    if (isConnected) allocation["HostResource"] = new[] { switchPath! };

                    return (PortPath: port.Path.Path, AllocXml: (string?)allocation.GetText(TextFormat.CimDtd20));
                });

            if (!portState.Success) return Failure(portState);
            if (!portState.HasData || string.IsNullOrEmpty(portState.Data.PortPath))
                return ApiResponse.Fail(SR.Error_Net_AllocNotFound, kind: ApiErrorKind.NotFound);

            if (!string.IsNullOrEmpty(portState.Data.AllocXml))
            {
                return await WmiApi.InvokeAsync(
                    ServiceWql,
                    "ModifyResourceSettings",
                    p => p["ResourceSettings"] = new string[] { portState.Data.AllocXml! });
            }

            if (!isConnected) return ApiResponse.Ok();

            string? settingsPath = await Task.Run(() =>
            {
                using var vm = WmiApi.GetVmComputerSystem(vmId);
                using var settings = vm is null ? null : WmiApi.GetVmSettings(vm);
                return settings?.Path?.Path;
            });
            if (string.IsNullOrEmpty(settingsPath))
                return ApiResponse.Fail(SR.Network_VmConfigReadFailed, kind: ApiErrorKind.OperationFailed);

            var templateXml = await WmiApi.QueryFirstAsync(
                $"SELECT * FROM {VmNetworkAdapterCreation.AllocationClass} WHERE InstanceID LIKE '%Default%'",
                allocation =>
                {
                    allocation["Parent"] = portState.Data.PortPath;
                    allocation["EnabledState"] = (ushort)2;
                    allocation["HostResource"] = new[] { switchPath! };
                    return allocation.GetText(TextFormat.CimDtd20);
                });
            if (!templateXml.Success) return Failure(templateXml);
            if (!templateXml.HasData || string.IsNullOrEmpty(templateXml.Data))
                return ApiResponse.Fail(SR.Network_ConnectionTemplateNotFound, kind: ApiErrorKind.NotFound);

            return await WmiApi.InvokeAsync(
                ServiceWql,
                "AddResourceSettings",
                p =>
                {
                    p["AffectedConfiguration"] = settingsPath;
                    p["ResourceSettings"] = new string[] { templateXml.Data! };
                });
        });
    }

    /// <summary>在要求接通网卡时检查是否存在可选虚拟交换机。</summary>
    /// <param name="isConnected">是否要求网卡连接虚拟交换机。</param>
    /// <param name="availableSwitchCount">当前可用虚拟交换机数量。</param>
    /// <returns>需要交换机但数量为零时返回说明，否则为 null。</returns>
    public static string? GetConnectionError(bool isConnected, int availableSwitchCount) =>
        isConnected && availableSwitchCount == 0 ? SR.Msg_Net_CreateSwitchFirst : null;

    internal static string? GetConnectionError(bool isConnected, ApiResponse<List<string?>> switches)
    {
        if (!isConnected) return null;
        if (!switches.Success) return switches.Error;
        return GetConnectionError(true, switches.Data?.Count(name => !string.IsNullOrEmpty(name)) ?? 0);
    }

    // ── 高级特性配置 ──────────────────────────────────────────────

    // 改静态 MAC：写网卡 setting(合成/旧版按 PortSettingClass 派发到对应类)的 Address + StaticMacAddress(本身不是 feature，用 ModifyResourceSettings)。
    // 输入空=改回动态(系统分配)。运行态沿用页面的不可修改规则；其余原生约束仍返回引擎错误。
    /// <summary>判断当前运行状态是否允许编辑 MAC 地址。</summary>
    /// <param name="isRunning">虚拟机当前是否处于活动状态。</param>
    /// <returns>未运行时为 true。</returns>
    internal static bool CanEditMacAddress(bool isRunning) => !isRunning;

    /// <summary>评估 MAC 地址的修改条件。</summary>
    /// <param name="state">查询得到的虚拟机电源状态。</param>
    /// <returns>是否允许修改、原因及需要的电源状态。</returns>
    public static VmModificationCondition GetMacModificationCondition(VmState state) => VmModificationCondition.PoweredOff(state);

    /// <summary>核对虚拟机状态后写入静态 MAC，空地址恢复由系统动态分配。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <param name="adapter">GetNetworkAdaptersAsync 返回并填入修改值的网卡；内部定位信息由 Core 保管。</param>
    /// <param name="newMac">新 MAC 字符串，会规范化并校验；空字符串用于恢复动态 MAC。</param>
    /// <returns>Success 表示写入成功，Error 为地址格式、状态或底层失败原因。</returns>
    public static async Task<ApiResponse> SetMacAddressAsync(
        Guid vmId, VmNetworkAdapter adapter, string newMac)
    {
        using var diagnosticScope = DiagnosticScope.Begin(vmId);
        if (diagnosticScope != null) DiagnosticScope.Target(ResourceKind.Nic, adapter?.DeviceId.ToString("D"));
        ArgumentNullException.ThrowIfNull(adapter);
        if (vmId == Guid.Empty)
            return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
        string? norm = string.IsNullOrWhiteSpace(newMac) ? string.Empty : VmNetworkService.NormalizeStaticMac(newMac);
        if (norm == null)
            return ApiResponse.Fail(SR.Error_Net_MacInvalid, kind: ApiErrorKind.InvalidArgument);
        string adapterId = adapter.Id;
        return await VmSettingsWriteLock.RunAsync(vmId, async () =>
        {
            var ownership = await ValidateAdapterOwnershipAsync(vmId, adapterId);
            if (!ownership.Success)
                return ownership;

            var state = await WmiApi.QueryFirstAsync(
                $"SELECT EnabledState FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(vmId)}",
                obj => VmMapper.MapState(Convert.ToUInt16(obj["EnabledState"])));
            if (!state.Success) return Failure(state);
            if (!state.HasData)
                return ApiResponse.Fail(SR.Error_Net_VmNotFound, kind: ApiErrorKind.NotFound);
            var condition = GetMacModificationCondition(state.Data);
            if (!condition.CanModify) return condition.ToResponse();

            bool toStatic = norm.Length == 12;
            string safeId = adapterId.Replace(@"\", @"\\").Replace("'", "\\'");

            // 按网卡类型派发到对应 setting 类(旧版=Emulated、合成=Synthetic;段数判断见 PortSettingClass)，一次定位、错误即真因。
            return await WmiApi.WithObjectAsync(
                wql: $"SELECT * FROM {PortSettingClass(adapterId)} WHERE InstanceID = '{safeId}'",
                modifier: obj =>
                {
                    obj["StaticMacAddress"] = toStatic;
                    if (toStatic) obj["Address"] = norm;
                },
                submitMethod: "ModifyResourceSettings", submitParamName: "ResourceSettings",
                wrapInArray: true, serviceWql: ServiceWql);
        });
    }

    /// <summary>只修改本次选择的VLAN字段；同字段按本次值覆盖。</summary>
    /// <param name="vmId">目标虚拟机 GUID。</param>
    /// <param name="adapter">查询所得网卡，承载设备身份与本次请求值；未选择的属性不回写。</param>
    /// <param name="changedProperties">要提交的 VLAN 属性名集合，使用 nameof，不能为空。切换模式时同时包含 VlanMode 和目标模式所需的字段；其他类别的属性名在任何查询或写入前拒绝。</param>
    /// <returns>成功或带原因的失败响应。切换 VLAN 模式时清理不兼容的旧模式字段。</returns>
    public static Task<ApiResponse> ApplyVlanSettingsAsync(Guid vmId, VmNetworkAdapter adapter,
        IReadOnlyCollection<string> changedProperties) => ApplySelectedFeatureAsync(vmId, adapter, changedProperties,
            "Msvm_EthernetSwitchPortVlanSettingData", VlanFields);

    /// <summary>只修改本次选择的带宽字段；同字段按本次值覆盖。</summary>
    /// <param name="vmId">目标虚拟机 GUID。</param>
    /// <param name="adapter">查询所得网卡，承载设备身份与本次请求值；未选择的属性不回写。</param>
    /// <param name="changedProperties">要提交的带宽属性名集合，不能为空。例如仅修改带宽上限时包含 <c>nameof(VmNetworkAdapter.BandwidthLimitBitsPerSecond)</c>，带宽保留值保持不变；其他类别的属性名在任何查询或写入前拒绝。</param>
    /// <returns>成功或带原因的失败响应。</returns>
    public static Task<ApiResponse> ApplyBandwidthSettingsAsync(Guid vmId, VmNetworkAdapter adapter,
        IReadOnlyCollection<string> changedProperties) => ApplySelectedFeatureAsync(vmId, adapter, changedProperties,
            "Msvm_EthernetSwitchPortBandwidthSettingData", BandwidthFields);

    /// <summary>只修改本次选择的安全字段；同字段按本次值覆盖。</summary>
    /// <param name="vmId">目标虚拟机 GUID。</param>
    /// <param name="adapter">查询所得网卡，承载设备身份与本次请求值；未选择的属性不回写。</param>
    /// <param name="changedProperties">非空属性名集合，使用 nameof；支持本接口所属安全字段，其他名称在任何查询或写入前拒绝。</param>
    /// <returns>成功或带原因的失败响应。</returns>
    public static Task<ApiResponse> ApplySecuritySettingsAsync(Guid vmId, VmNetworkAdapter adapter,
        IReadOnlyCollection<string> changedProperties) => ApplySelectedFeatureAsync(vmId, adapter, changedProperties,
            "Msvm_EthernetSwitchPortSecuritySettingData", SecurityFields);

    /// <summary>只修改本次选择的卸载字段；同字段按本次值覆盖。</summary>
    /// <param name="vmId">目标虚拟机 GUID。</param>
    /// <param name="adapter">查询所得网卡，承载设备身份与本次请求值；未选择的属性不回写。</param>
    /// <param name="changedProperties">非空属性名集合，使用 nameof；支持本接口所属卸载字段，其他名称在任何查询或写入前拒绝。</param>
    /// <returns>成功或带原因的失败响应。</returns>
    public static Task<ApiResponse> ApplyOffloadSettingsAsync(Guid vmId, VmNetworkAdapter adapter,
        IReadOnlyCollection<string> changedProperties) => ApplySelectedFeatureAsync(vmId, adapter, changedProperties,
            "Msvm_EthernetSwitchPortOffloadSettingData", OffloadFields);
    /// <summary>应用选中的安全与卸载字段。</summary>
    /// <param name="vmId">目标虚拟机 GUID。</param>
    /// <param name="adapter">查询所得网卡及请求值。</param>
    /// <param name="changedProperties">安全或卸载属性名的非空集合，使用 nameof。</param>
    /// <returns>仅返回整体成败；需要分别显示安全与卸载设置结果时使用 ApplySecurityAndOffloadSettingsWithResultAsync。</returns>
    public static async Task<ApiResponse> ApplySecurityAndOffloadSettingsAsync(Guid vmId, VmNetworkAdapter adapter,
        IReadOnlyCollection<string> changedProperties)
    {
        var result = await ApplySecurityAndOffloadSettingsWithResultAsync(vmId, adapter, changedProperties);
        return result.Success ? ApiResponse.Ok() : ApiResponse.Fail(result.Message, result.Failure?.Code ?? -1, result.Failure?.Source ?? ApiErrorSource.None, kind: result.Failure?.Kind ?? ApiErrorKind.Unspecified);
    }

    /// <summary>应用安全与卸载设置，并分别返回两个步骤的结果。先应用安全设置，再应用卸载设置；后一步失败时，已经成功的安全设置保留。</summary>
    /// <param name="vmId">目标虚拟机 GUID。</param>
    /// <param name="adapter">查询所得网卡及请求值。</param>
    /// <param name="changedProperties">安全或卸载属性名的非空集合，使用 nameof；开始前复制全部请求值。</param>
    /// <returns>整体结果及各类别是否已执行成功；未选择的类别为 false。</returns>
    public static async Task<VmNetworkSettingsApplyResult> ApplySecurityAndOffloadSettingsWithResultAsync(Guid vmId,
        VmNetworkAdapter adapter, IReadOnlyCollection<string> changedProperties)
    {
        using var diagnosticScope = DiagnosticScope.Begin(vmId);
        SettingsSelection<VmNetworkAdapter> selection;
        try { selection = SettingsSelection<VmNetworkAdapter>.Capture(adapter, changedProperties, SecurityFields.Concat(OffloadFields)); }
        catch (ArgumentException ex) { return new(false, ex.Message, false, false) { Failure = ApiFailure.From(ex) }; }
        if (diagnosticScope != null) DiagnosticScope.Target(ResourceKind.Nic, adapter.DeviceId.ToString("D"));
        string id = adapter.Id;
        try
        {
            return await HostResourceLock.RunAsync(VmSettingsWriteLock.Resource(vmId), ApplyUnderLockAsync);
        }
        catch (Exception error)
        {
            return new(false, error.Message, false, false) { Failure = ApiFailure.From(error) };
        }

        async Task<VmNetworkSettingsApplyResult> ApplyUnderLockAsync()
        {
            var ownership = await ValidateAdapterOwnershipAsync(vmId, id);
            if (!ownership.Success) return new(false, ownership.Error, false, false) { Failure = ApiFailure.From(ownership) };
            var featureCheck = await ValidateAdapterFeaturesAsync(vmId, id, selection);
            if (!featureCheck.Success) return new(false, featureCheck.Error, false, false) { Failure = ApiFailure.From(featureCheck) };
            bool securityDone = false, offloadDone = false;
            if (selection.Names.Any(SecurityFields.Contains))
            {
                var security = await ApplyCapturedFeatureAsync(id, "Msvm_EthernetSwitchPortSecuritySettingData", selection);
                if (!security.Success) return new(false, security.Error, false, false) { Failure = ApiFailure.From(security), Security = OperationStepResult.From("Security", security) };
                securityDone = true;
            }
            if (selection.Names.Any(OffloadFields.Contains))
            {
                var offload = await ApplyCapturedFeatureAsync(id, "Msvm_EthernetSwitchPortOffloadSettingData", selection);
                if (!offload.Success) return new(false, offload.Error, securityDone, false) { Failure = ApiFailure.From(offload), Offload = OperationStepResult.From("Offload", offload) };
                offloadDone = true;
            }
            return new(true, string.Empty, securityDone, offloadDone);
        }
    }

    internal static async Task<ApiResponse> ApplySecurityAndOffloadSettingsAsync(
        Func<Task<ApiResponse>> applySecurity,
        Func<Task<ApiResponse>> applyOffload)
    {
        var result = await ApplySecurityAndOffloadSettingsWithResultAsync(applySecurity, applyOffload);
        return result.Success ? ApiResponse.Ok() : ApiResponse.Fail(result.Message);
    }

    internal static async Task<VmNetworkSettingsApplyResult> ApplySecurityAndOffloadSettingsWithResultAsync(
        Func<Task<ApiResponse>> applySecurity,
        Func<Task<ApiResponse>> applyOffload)
    {
        using var diagnosticScope = DiagnosticScope.Begin();
        var security = await applySecurity();
        if (!security.Success)
            return new(false, SR.Error_Net_Security(security.Error), false, false) { Failure = ApiFailure.From(security), Security = OperationStepResult.From("Security", security) };

        var offload = await applyOffload();
        if (!offload.Success)
            return new(false, SR.Error_Net_Offload(offload.Error), true, false) { Failure = ApiFailure.From(offload), Offload = OperationStepResult.From("Offload", offload) };

        return new(true, string.Empty, true, true);
    }

    // ── 内部逻辑 ──────────────────────────────────────────────

    private static async Task<(bool Success, string Message)> ToLegacyAsync(Task<ApiResponse> operation)
    {
        var result = await operation;
        return (result.Success, result.Error);
    }

    private static ApiResponse Failure<T>(ApiResponse<T> result) =>
        ApiResponse.FromFailure(result);

    private static async Task<ApiResponse> ValidateAdapterOwnershipAsync(Guid vmId, string id)
    {
        if (vmId == Guid.Empty)
            return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
        if (string.IsNullOrWhiteSpace(id))
            return ApiResponse.Fail(SR.Network_QueriedAdapterRequired, kind: ApiErrorKind.InvalidArgument);
        var vm = await WmiApi.QueryFirstAsync(
            $"SELECT Name FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(vmId)}",
            obj => obj["Name"]?.ToString());
        if (!vm.Success) return Failure(vm);
        if (!vm.HasData) return ApiResponse.Fail(SR.Error_Net_VmNotFound, kind: ApiErrorKind.NotFound);
        if (!Guid.TryParse(vm.Data, out Guid actualVmId)
            || !id.StartsWith($"Microsoft:{actualVmId:D}\\", StringComparison.OrdinalIgnoreCase))
            return ApiResponse.Fail(SR.Network_AdapterNotOwnedByVm, kind: ApiErrorKind.Conflict);
        return ApiResponse.Ok();
    }

    private static bool IsLegacyAdapterId(string instanceId) =>
        (instanceId ?? "").Split('\\').Length >= 3;

    // 网卡 setting 所在的 WMI 类: 旧版网卡 InstanceID 3 段(Microsoft:VMGUID\DEVICEGUID\0)属 Emulated 类，
    // 两段式 Microsoft:VMGUID\DEVICEGUID 标识对应标准网卡。
    private static string PortSettingClass(string instanceId) =>
        IsLegacyAdapterId(instanceId)
            ? "Msvm_EmulatedEthernetPortSettingData"
            : "Msvm_SyntheticEthernetPortSettingData";

    private static async Task<ApiResponse> EnsureAndModifyFeatureAsync(
        string portId, string featureClass, Action<ManagementObject> updateAction)
    {
        try
        {
            string escapedId = WmiApi.Escape(portId);

            var xmlInfo = await WmiApi.QueryFirstAsync(
                $"SELECT * FROM {PortSettingClass(portId)} WHERE InstanceID = '{escapedId}'",
                port =>
                {
                    using var allocations = port.GetRelated("Msvm_EthernetPortAllocationSettingData");
                    using var allocation = allocations.Cast<ManagementObject>().SingleOrDefault();
                    if (allocation == null) return null;

                    using var related = allocation.GetRelated(
                        featureClass, "Msvm_EthernetPortSettingDataComponent",
                        null, null, null, null, false, null);
                    using var existing = related.Cast<ManagementObject>().SingleOrDefault();

                    if (existing != null)
                    {
                        updateAction(existing);
                        return new { IsNew = false, Xml = existing.GetText(TextFormat.CimDtd20), Target = string.Empty };
                    }
                    else
                    {
                        using var template = GetDefaultFeatureTemplate(featureClass);
                        if (template == null) return null;
                        template["InstanceID"] = Guid.NewGuid().ToString();
                        updateAction(template);
                        return new { IsNew = true, Xml = template.GetText(TextFormat.CimDtd20), Target = allocation.Path.Path };
                    }
                });

            if (!xmlInfo.Success) return Failure(xmlInfo);
            if (!xmlInfo.HasData || xmlInfo.Data == null)
                return ApiResponse.Fail(SR.Error_Net_ConfigObject);

            var info = xmlInfo.Data;
            string method = info.IsNew ? "AddFeatureSettings" : "ModifyFeatureSettings";

            var result = await WmiApi.InvokeAsync(
                ServiceWql,
                method,
                p =>
                {
                    p["FeatureSettings"] = new string[] { info.Xml };
                    if (info.IsNew) p["AffectedConfiguration"] = info.Target;
                });

            return result;
        }
        catch (Exception ex)
        {
            return ApiResponse.Fail(ex.Message, exception: ex, kind: ApiErrorKind.OperationFailed);
        }
    }

    // ── 业务逻辑 ──────────────────────────────────────────────────

    private static void ParseFeatureSettings(VmNetworkAdapter adapter, ManagementObject feature)
    {
        string cls = feature.ClassPath.ClassName;

        if (cls == "Msvm_EthernetSwitchPortVlanSettingData")
        {
            uint rawMode = feature.TryGet<uint>("OperationMode") ?? 0;
            adapter.AccessVlanId = (int)(feature.TryGet<uint>("AccessVlanId") ?? 0);
            adapter.VlanMode = ReadVlanMode(rawMode, adapter.AccessVlanId);
            adapter.NativeVlanId = (int)(feature.TryGet<uint>("NativeVlanId") ?? 0);
            adapter.PvlanMode = (PvlanMode)(feature.TryGet<uint>("PvlanMode") ?? 0);
            adapter.PvlanPrimaryId = (int)(feature.TryGet<uint>("PrimaryVlanId") ?? 0);
            adapter.PvlanSecondaryId = (int)(feature.TryGet<uint>("SecondaryVlanId") ?? 0);
            if (feature.HasProperty("TrunkVlanIdArray") && feature["TrunkVlanIdArray"] is ushort[] trunks)
                adapter.TrunkAllowedVlanIds = trunks.Select(x => (int)x).ToList();
            if (feature.HasProperty("SecondaryVlanIdArray") && feature["SecondaryVlanIdArray"] is ushort[] secondary)
                adapter.PvlanSecondaryIds = secondary.Select(x => (int)x).ToList();
        }
        else if (cls == "Msvm_EthernetSwitchPortBandwidthSettingData")
        {
            adapter.BandwidthLimitBitsPerSecond = (feature.TryGet<ulong>("Limit") ?? 0);
            adapter.BandwidthReservationBitsPerSecond = (feature.TryGet<ulong>("Reservation") ?? 0);
        }
        else if (cls == "Msvm_EthernetSwitchPortSecuritySettingData")
        {
            adapter.MacSpoofingAllowed = feature.TryGet<bool>("AllowMacSpoofing") ?? false;
            adapter.DhcpGuardEnabled = feature.TryGet<bool>("EnableDhcpGuard") ?? false;
            adapter.RouterGuardEnabled = feature.TryGet<bool>("EnableRouterGuard") ?? false;
            adapter.TeamingAllowed = feature.TryGet<bool>("AllowTeaming") ?? false;
            adapter.MonitorMode = (PortMonitorMode)(feature.TryGet<byte>("MonitorMode") ?? 0);
            adapter.StormLimit = feature.TryGet<uint>("StormLimit") ?? 0;
        }
        else if (cls == "Msvm_EthernetSwitchPortOffloadSettingData")
        {
            adapter.VmqEnabled = (feature.TryGet<uint>("VMQOffloadWeight") ?? 0) > 0;
            adapter.SriovEnabled = (feature.TryGet<uint>("IOVOffloadWeight") ?? 0) > 0;
            adapter.IpsecOffloadEnabled = (feature.TryGet<uint>("IPSecOffloadLimit") ?? 0) > 0;
        }
    }

    private static Task<ApiResponse<string?>> GetSwitchNameByGuidAsync(string? guid)
    {
        if (string.IsNullOrEmpty(guid)) return Task.FromResult(ApiResponse<string?>.Empty());
        return WmiApi.QueryFirstAsync(
            $"SELECT ElementName FROM Msvm_VirtualEthernetSwitch WHERE Name = '{WmiApi.Escape(guid)}'",
            obj => obj["ElementName"]?.ToString());
    }

    private static ManagementObject? GetDefaultFeatureTemplate(string className)
    {
        using var svcForScope = WmiApi.GetVirtualSystemManagementService();
        using var searcher = new ManagementObjectSearcher(svcForScope.Scope,
            new ObjectQuery($"SELECT * FROM {className} WHERE InstanceID LIKE '%Default%'"));
        using var col = searcher.Get();
        return col.Cast<ManagementObject>().FirstOrDefault();
    }
}
