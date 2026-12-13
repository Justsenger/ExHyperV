using ExHyperV.Models;
using ExHyperV.Tools;
using System.IO;
using System.Management;
using System.Text.RegularExpressions;

namespace ExHyperV.Services
{
    public partial class VmQueryService
    {
        private readonly object _switchCacheLock = new();
        private IReadOnlyDictionary<string, string> _switchNameCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Regex DiskDeviceIdRegex = new Regex("DeviceID=\"([^\"]+)\"", RegexOptions.Compiled);

        private const string QuerySummary = "SELECT Name, ElementName, EnabledState, UpTime, NumberOfProcessors, MemoryUsage FROM Msvm_SummaryInformation";
        private const string QueryMemSettings = "SELECT InstanceID, VirtualQuantity FROM Msvm_MemorySettingData WHERE ResourceType = 4";
        private const string QuerySettings = "SELECT ConfigurationID, InstanceID, VirtualSystemSubType, Version FROM Msvm_VirtualSystemSettingData WHERE VirtualSystemType = 'Microsoft:Hyper-V:System:Realized'";
        private const string QueryGpuPvSettings = "SELECT InstanceID, HostResource FROM Msvm_GpuPartitionSettingData";
        private const string QuerySwitches = "SELECT Name, ElementName FROM Msvm_VirtualEthernetSwitch";
        private const string QueryGuestNetwork = "SELECT InstanceID, IPAddresses FROM Msvm_GuestNetworkAdapterConfiguration";

        private sealed record DiskAlloc(string InstanceID, string Parent, string[] Paths, int ResourceType);
        private sealed record HvDisk(string DeviceID, int DriveNumber);
        private sealed record HostDisk(int Index, string Model, long Size, string PnpId);
        private sealed record SummaryItem(string Id, string Name, ushort State, int Cpu, VmDynamicMemoryData Memory, ulong Uptime);
        private sealed record MemItem(string FullId, double StartupRam);
        private sealed record ConfigItem(string VmGuid, string InstanceId, int Gen, string Ver);
        private sealed record GpuPvItem(string InstanceID, string[] HostResources);
        private sealed record PortItem(string InstanceID, string ElementName, string Address);
        private sealed record AllocItem(string InstanceID, string EnabledState, string[] HostResource);
        private sealed record SwitchItem(string Guid, string Name);
        private sealed record GuestNetItem(string InstanceID, string[] IPAddresses);

        /// <summary>汇集虚拟机及设备配置生成完整列表视图，只需少量字段时使用 QueryAsync。</summary>
        /// <returns>成功时返回虚拟机列表及可选读取问题；必需摘要、配置、元数据、内存、存储或网卡基础读取失败时返回失败，不伪装为空列表。</returns>
        /// <remarks>可选 GPU 能力、来宾 IP 和友好名称读取失败时保留可用列表及既有显示回退，并在 Issues 中报告原生原因；使用 IsComplete 区分完整与部分结果。</remarks>
        public async Task<ApiResponse<VmInventorySnapshot>> GetVmListAsync()
        {
            try { return ApiResponse<VmInventorySnapshot>.Ok(await GetVmListCoreAsync().ConfigureAwait(false)); }
            catch (InventoryReadException ex)
            {
                var failure = ex.Result;
                return ApiResponse<VmInventorySnapshot>.Fail(failure.Error, failure.Code, failure.ErrorSource, failure.Exception, failure.ErrorKind);
            }
            catch (Exception ex) { return ApiResponse<VmInventorySnapshot>.Fail(ex.Message, exception: ex, kind: ApiErrorKind.OperationFailed); }
        }

        private async Task<VmInventorySnapshot> GetVmListCoreAsync()
        {
            const string QueryVirtualDiskAllocations = "SELECT InstanceID, Parent, HostResource, ResourceType FROM Msvm_StorageAllocationSettingData WHERE ResourceType = 31 OR ResourceType = 16";
            const string QueryPhysicalDiskAllocations = "SELECT InstanceID, Parent, HostResource, ResourceType FROM Msvm_ResourceAllocationSettingData WHERE ResourceType = 17";

            var vDiskTask = WmiApi.QueryAsync(QueryVirtualDiskAllocations, obj => new DiskAlloc(
                obj["InstanceID"]?.ToString() ?? "",
                obj["Parent"]?.ToString() ?? "",
                obj["HostResource"] as string[] ?? (obj["HostResource"] is string s1 ? new[] { s1 } : Array.Empty<string>()),
                Convert.ToInt32(obj["ResourceType"] ?? 0)
            ), WmiScope.HyperV);

            var pDiskTask = WmiApi.QueryAsync(QueryPhysicalDiskAllocations, obj => new DiskAlloc(
                obj["InstanceID"]?.ToString() ?? "",
                obj["Parent"]?.ToString() ?? "",
                obj["HostResource"] as string[] ?? (obj["HostResource"] is string s2 ? new[] { s2 } : Array.Empty<string>()),
                Convert.ToInt32(obj["ResourceType"] ?? 0)
            ), WmiScope.HyperV);

            var hvDiskTask = WmiApi.QueryAsync(
                "SELECT DeviceID, DriveNumber FROM Msvm_DiskDrive WHERE DriveNumber IS NOT NULL",
                obj => new HvDisk(
                    obj["DeviceID"]?.ToString() ?? "",
                    Convert.ToInt32(obj["DriveNumber"] ?? -1)
                ), WmiScope.HyperV);

            var hostDiskTask = WmiApi.QueryAsync(
                "SELECT Index, Model, Size, SerialNumber, PNPDeviceID FROM Win32_DiskDrive",
                obj => new HostDisk(
                    Convert.ToInt32(obj["Index"] ?? -1),
                    obj["Model"]?.ToString() ?? "",
                    Convert.ToInt64(obj["Size"] ?? 0L),
                    obj["PNPDeviceID"]?.ToString() ?? ""
                ), WmiScope.CimV2);

            var summaryTask = WmiApi.QueryAsync(QuerySummary, obj => {
                ushort state = Convert.ToUInt16(obj["EnabledState"] ?? (ushort)0);
                return new SummaryItem(
                    obj["Name"]?.ToString() ?? "",
                    obj["ElementName"]?.ToString() ?? "",
                    state,
                    Convert.ToInt32(obj["NumberOfProcessors"] ?? 1),
                    MapRuntimeMemory(obj["MemoryUsage"], null, state, null, DateTimeOffset.UtcNow),
                    Convert.ToUInt64(obj["UpTime"] ?? 0UL)
                );
            }, WmiScope.HyperV);

            var memTask = WmiApi.QueryAsync(QueryMemSettings, obj => new MemItem(
                obj["InstanceID"]?.ToString() ?? "",
                Convert.ToDouble(obj["VirtualQuantity"] ?? 0)
            ), WmiScope.HyperV);

            var configTask = WmiApi.QueryAsync(QuerySettings, obj => {
                string subType = obj["VirtualSystemSubType"]?.ToString() ?? "";
                int gen = subType.EndsWith(":1") ? 1 : (subType.EndsWith(":2") ? 2 : 0);
                return new ConfigItem(
                    obj["ConfigurationID"]?.ToString()?.Trim('{', '}').ToUpper() ?? "",
                    obj["InstanceID"]?.ToString() ?? "",
                    gen,
                    obj["Version"]?.ToString() ?? "0.0"
                );
            }, WmiScope.HyperV);

            var metadataTask = VmMetadataService.ReadAllAsync();

            var gpuPvTask = WmiApi.QueryAsync(QueryGpuPvSettings, obj => new GpuPvItem(
                obj["InstanceID"]?.ToString() ?? "",
                obj["HostResource"] as string[] ?? Array.Empty<string>()
            ), WmiScope.HyperV);

            // 主机可分区 GPU：Win10 早期 GpuPartitionSettingData.HostResource 只写读空，用它做 GpuName 兜底。
            var partGpuTask = WmiApi.QueryAsync("SELECT Name FROM Msvm_PartitionableGpu",
                obj => obj["Name"]?.ToString() ?? "", WmiScope.HyperV);

            var pciMapTask = GetHostVideoControllerMapAsync();

            var allPortsTask = WmiApi.QueryAsync(
                "SELECT ElementName, InstanceID, Address FROM Msvm_SyntheticEthernetPortSettingData",
                obj => new PortItem(
                    obj["InstanceID"]?.ToString() ?? "",
                    obj["ElementName"]?.ToString() ?? "",
                    obj["Address"]?.ToString() ?? ""
                ), WmiScope.HyperV);

            var allEmulatedPortsTask = WmiApi.QueryAsync(
                "SELECT ElementName, InstanceID, Address FROM Msvm_EmulatedEthernetPortSettingData",
                obj => new PortItem(
                    obj["InstanceID"]?.ToString() ?? "",
                    obj["ElementName"]?.ToString() ?? "",
                    obj["Address"]?.ToString() ?? ""
                ), WmiScope.HyperV);

            var allAllocsTask = WmiApi.QueryAsync(
                "SELECT EnabledState, InstanceID, HostResource FROM Msvm_EthernetPortAllocationSettingData",
                obj => new AllocItem(
                    obj["InstanceID"]?.ToString() ?? "",
                    obj["EnabledState"]?.ToString() ?? "",
                    obj["HostResource"] as string[] ?? Array.Empty<string>()
                ), WmiScope.HyperV);

            var allSwitchesTask = WmiApi.QueryAsync(QuerySwitches, obj => new SwitchItem(
                obj["Name"]?.ToString() ?? "",
                obj["ElementName"]?.ToString() ?? ""
            ), WmiScope.HyperV);

            var vlanTask = WmiApi.QueryAsync("SELECT InstanceID, OperationMode, AccessVlanId FROM Msvm_EthernetSwitchPortVlanSettingData",
                obj => (Key: NetworkDeviceKey(obj["InstanceID"]?.ToString()), Mode: Convert.ToUInt32(obj["OperationMode"]),
                    Access: Convert.ToInt32(obj["AccessVlanId"])), WmiScope.HyperV);
            var guestNetTask = WmiApi.QueryAsync(QueryGuestNetwork, obj => new GuestNetItem(
                obj["InstanceID"]?.ToString() ?? "",
                obj["IPAddresses"] as string[] ?? Array.Empty<string>()
            ), WmiScope.HyperV);

            await Task.WhenAll(vDiskTask, pDiskTask, hvDiskTask, hostDiskTask,
                summaryTask, memTask, configTask, gpuPvTask, pciMapTask,
                allPortsTask, allEmulatedPortsTask, allAllocsTask, allSwitchesTask, guestNetTask, vlanTask, partGpuTask, metadataTask).ConfigureAwait(false);

            RequireInventoryRead(summaryTask.Result, "VirtualMachineSummary");
            RequireInventoryRead(configTask.Result, "VirtualMachineConfiguration");
            RequireInventoryRead(metadataTask.Result, "VirtualMachineMetadata");
            RequireInventoryRead(memTask.Result, "MemoryConfiguration");
            RequireInventoryRead(vDiskTask.Result, "VirtualStorageAttachments");
            RequireInventoryRead(pDiskTask.Result, "PhysicalStorageAttachments");
            RequireInventoryRead(hvDiskTask.Result, "VirtualMachinePhysicalDisks");
            RequireInventoryRead(hostDiskTask.Result, "HostPhysicalDisks");
            RequireInventoryRead(allPortsTask.Result, "NetworkAdapters");
            RequireInventoryRead(allEmulatedPortsTask.Result, "EmulatedNetworkAdapters");
            RequireInventoryRead(allAllocsTask.Result, "NetworkConnections");
            var issues = new List<VmQueryIssue>();
            AddInventoryIssue(issues, gpuPvTask.Result, "GpuAssignments", optionalClass: true);
            AddInventoryIssue(issues, partGpuTask.Result, "PartitionableGpus", optionalClass: true);
            AddInventoryIssue(issues, pciMapTask.Result, "VideoControllerNames");
            AddInventoryIssue(issues, allSwitchesTask.Result, "SwitchNames");
            AddInventoryIssue(issues, guestNetTask.Result, "GuestIpAddresses");
            var metadataRows = (metadataTask.Result.Data ?? throw new InvalidDataException("VirtualMachineMetadata")).ToDictionary(row => row.Id, row => row.Items,
                StringComparer.OrdinalIgnoreCase);

            // ── 取出数据 ──────────────────────────────────────────
            var vDisks = vDiskTask.Result.Data ?? new List<DiskAlloc>();
            var pDisks = pDiskTask.Result.Data ?? new List<DiskAlloc>();
            var hvDisks = hvDiskTask.Result.Data ?? new List<HvDisk>();
            var hostDisks = hostDiskTask.Result.Data ?? new List<HostDisk>();
            var summaries = summaryTask.Result.Data ?? new List<SummaryItem>();
            var memList = memTask.Result.Data ?? new List<MemItem>();
            var configs = configTask.Result.Data ?? new List<ConfigItem>();
            var gpuPvList = gpuPvTask.Result.Data ?? new List<GpuPvItem>();
            var allPorts = (allPortsTask.Result.Data ?? new List<PortItem>())
                .Concat(allEmulatedPortsTask.Result.Data ?? new List<PortItem>()).ToList();
            var allAllocs = allAllocsTask.Result.Data ?? new List<AllocItem>();
            var allSwitches = allSwitchesTask.Result.Data ?? new List<SwitchItem>();
            var guestNet = guestNetTask.Result.Data ?? new List<GuestNetItem>();
            var pciFriendlyNames = pciMapTask.Result.Data ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // ── 构建辅助映射表 ────────────────────────────────────
            var hvDiskMap = hvDisks
                .Where(d => !string.IsNullOrEmpty(d.DeviceID))
                .ToDictionary(d => d.DeviceID.Replace("\\\\", "\\"), d => d.DriveNumber, StringComparer.OrdinalIgnoreCase);

            var osDiskMap = hostDisks
                .Where(d => d.Index >= 0)
                .ToDictionary(d => d.Index, d => d);

            var configMap = configs
                .Where(x => !string.IsNullOrEmpty(x.VmGuid))
                .ToDictionary(x => x.VmGuid, x => x, StringComparer.OrdinalIgnoreCase);

            // 用已实现配置的完整标识匹配 KVP 组件，不把快照中的旧选择混入当前列表。
            var osTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var config in configMap.Values)
            {
                string componentId = config.InstanceId + "\\" + VmMetadataService.ComponentId;
                if (!metadataRows.TryGetValue(componentId, out var items))
                    throw new InvalidOperationException(SR.Query_KvpComponentReadFailed);
                var metadata = VmMetadataService.ParseItems(items);
                if (metadata.TryGetValue(VmMetadataService.OsTypeKey, out string? osType)
                    && !string.IsNullOrEmpty(osType))
                    osTypes[config.VmGuid] = osType;
            }

            AddInventoryIssue(issues, vlanTask.Result, "Vlan");
            var vlans = (vlanTask.Result.Data ?? []).Where(v => v.Key != null).ToLookup(v => v.Key);
            var guestIpMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in guestNet)
            {
                string? key = NetworkDeviceKey(item.InstanceID);
                if (!string.IsNullOrEmpty(key))
                    guestIpMap[key] = item.IPAddresses.ToList();
            }

            // Win10 早期 HostResource 只写读空 → 拿不到 PCI 名。用主机第一块可分区 GPU 的名字兜底
            // （与 GetVmGpuAdaptersAsync 的 Win10 兜底同源；单卡场景就是它）。
            string? fallbackGpuName = null;
            foreach (var pg in (partGpuTask.Result.Data ?? new List<string>()))
            {
                string pid = ExtractPciId(pg) ?? "";
                if (!string.IsNullOrEmpty(pid) && pciFriendlyNames.TryGetValue(pid, out var nm)) { fallbackGpuName = nm; break; }
            }

            var gpuMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var gpuOwners = new HashSet<Guid>();
            bool gpuPresenceReliable = gpuPvTask.Result.Success;
            foreach (var setting in gpuPvList)
            {
                string guid = ExtractFirstGuid(setting.InstanceID) ?? "";
                if (!Guid.TryParse(guid, out var ownerId) || ownerId == Guid.Empty)
                {
                    gpuPresenceReliable = false;
                    continue;
                }
                gpuOwners.Add(ownerId);
                string? gpuName = null;
                if (setting.HostResources.Length > 0)
                {
                    string pciId = ExtractPciId(setting.HostResources[0]) ?? "";
                    if (!string.IsNullOrEmpty(pciId)) pciFriendlyNames.TryGetValue(pciId, out gpuName);
                }
                if (string.IsNullOrEmpty(gpuName)) gpuName = fallbackGpuName;   // Win10 兜底
                if (!string.IsNullOrEmpty(gpuName)) gpuMap[guid] = gpuName;
            }
            if (gpuPvTask.Result.Success && !gpuPresenceReliable)
                issues.Add(new("GpuAssignments", SR.Query_GpuAssignmentInvalidVmIdentity,
                    ApiErrorKind.OperationFailed, ApiErrorSource.Wmi, -1));

            var switchNames = UpdateSwitchNameCache(allSwitchesTask.Result.Success,
                allSwitches.Select(sw => new KeyValuePair<string, string>(sw.Guid, sw.Name)));

            var allocsMap = allAllocs
                .GroupBy(a => {
                    int idx = a.InstanceID.LastIndexOf('\\');
                    return idx > 0 ? a.InstanceID.Substring(0, idx) : a.InstanceID;
                }, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var vmAdaptersMap = new Dictionary<string, List<VmNetworkAdapter>>(StringComparer.OrdinalIgnoreCase);
            foreach (var port in allPorts)
            {
                string vmGuid = ExtractFirstGuid(port.InstanceID) ?? "";
                if (string.IsNullOrEmpty(vmGuid)) continue;

                var adapter = new VmNetworkAdapter
                {
                    Id = port.InstanceID,
                    Name = port.ElementName,
                    MacAddress = FormatMac(port.Address),
                    IsLegacy = port.InstanceID.Split('\\').Length >= 3
                };

                if (allocsMap.TryGetValue(port.InstanceID, out var alloc))
                {
                    adapter.IsConnected = VmNetworkService.ConnectionEnabled(alloc.EnabledState, alloc.HostResource);
                    if (alloc.HostResource.Length > 0)
                    {
                        adapter.SwitchId = VmNetworkService.TargetSwitchId(alloc.HostResource[0]);
                        if (adapter.SwitchId is Guid switchId && switchNames.TryGetValue(switchId.ToString("D"), out var sName))
                            adapter.SwitchIdentity = sName;
                    }
                }

                string? devKey = NetworkDeviceKey(port.InstanceID);
                if (devKey != null && guestIpMap.TryGetValue(devKey, out var ips))
                    adapter.IpAddresses = ips;
                var reported = adapter.IpAddresses ?? [];
                adapter.IpAddresses = VmIpService.ResolveAdapterAddresses(port.Address, reported).Addresses
                    .Concat(reported.Where(ip => System.Net.IPAddress.TryParse(ip, out _))).Distinct().ToList();
                if (devKey != null && vlans[devKey].ToArray() is [var vlan])
                {
                    adapter.VlanMode = VmNetworkService.ReadVlanMode(vlan.Mode, vlan.Access);
                    adapter.AccessVlanId = vlan.Access;
                }
                else adapter.VlanMode = vlanTask.Result.Success ? VlanOperationMode.Off : VlanOperationMode.Unknown;

                if (!vmAdaptersMap.ContainsKey(vmGuid))
                    vmAdaptersMap[vmGuid] = new List<VmNetworkAdapter>();
                vmAdaptersMap[vmGuid].Add(adapter);
            }

            // ── 组装 VmInstance（Model）列表 ─────────────────────
            var resultList = new List<VmInstance>();
            var seenVmIds = new HashSet<Guid>();
            // 本次组装按需复用原生信息缓冲区，文件句柄在每次读取后释放。
            using var diskSettings = new DiskSettingsReader();

            foreach (var s in summaries)
            {
                string vmGuidKey = s.Id.Trim('{', '}').ToUpper();
                if (!Guid.TryParse(s.Id, out var vmGuid) || vmGuid == Guid.Empty)
                    throw new InvalidOperationException(SR.Query_VmSummaryInvalidGuid);
                if (!seenVmIds.Add(vmGuid))
                    throw new InvalidOperationException(SR.Query_VmSummaryDuplicateGuid);
                var vmInfo = new VmInstance(vmGuid, s.Name);

                if (vmAdaptersMap.TryGetValue(vmGuidKey, out var adapters))
                {
                    foreach (var a in adapters) vmInfo.NetworkAdapters.Add(a);
                    vmInfo.MacAddress = adapters.FirstOrDefault()?.MacAddress ?? "00:00:00:00:00:00";
                    vmInfo.IpAddress = VmIpService.GetPrimaryAddress(adapters);
                }

                var allDiskResources = vDisks.Concat(pDisks)
                    .Where(d => d.Parent.ToUpper().Contains(vmGuidKey) || d.InstanceID.ToUpper().Contains(vmGuidKey))
                    .ToList();

                foreach (var d in allDiskResources)
                {
                    if (d.Paths.Length == 0) continue;
                    string pathRaw = d.Paths[0];
                    string cleanPath = pathRaw.Replace("\"", "").Trim();
                    if (string.IsNullOrEmpty(cleanPath)) continue;

                    bool isPhysical = cleanPath.Contains("Msvm_DiskDrive", StringComparison.OrdinalIgnoreCase)
                                   || cleanPath.ToUpper().Contains("PHYSICALDRIVE");

                    if (isPhysical)
                    {
                        int dNum = -1;
                        var devMatch = DiskDeviceIdRegex.Match(pathRaw);
                        if (devMatch.Success)
                        {
                            string devId = devMatch.Groups[1].Value.Replace("\\\\", "\\");
                            if (hvDiskMap.TryGetValue(devId, out int mapped)) dNum = mapped;
                        }
                        else if (cleanPath.ToUpper().Contains("PHYSICALDRIVE"))
                        {
                            var numMatch = Regex.Match(cleanPath, @"PHYSICALDRIVE(\d+)", RegexOptions.IgnoreCase);
                            if (numMatch.Success) int.TryParse(numMatch.Groups[1].Value, out dNum);
                        }

                        if (dNum != -1 && osDiskMap.TryGetValue(dNum, out var hostInfo))
                        {
                            vmInfo.Disks.Add(new VmDiskStatus
                            {
                                Name = hostInfo.Model,
                                Path = $"PhysicalDrive{dNum}",
                                CurrentSize = hostInfo.Size,
                                MaxSize = hostInfo.Size,
                                SizeSample = new(hostInfo.Size > 0 ? PerformanceSampleState.Valid : PerformanceSampleState.Unavailable, DateTimeOffset.UtcNow),
                                CapacitySample = new(hostInfo.Size > 0 ? PerformanceSampleState.Valid : PerformanceSampleState.Unavailable, DateTimeOffset.UtcNow),
                                DiskType = "Physical",
                                PnpDeviceId = hostInfo.PnpId
                            });
                        }
                    }
                    else if (cleanPath.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
                    {
                        long size = 0;
                        PerformanceSampleInfo sizeSample;
                        try { size = new FileInfo(cleanPath).Length; sizeSample = new(PerformanceSampleState.Valid, DateTimeOffset.UtcNow); }
                        catch (Exception error) { sizeSample = new(PerformanceSampleState.Failed, DateTimeOffset.UtcNow, error.Message); }
                        vmInfo.Disks.Add(new VmDiskStatus
                        {
                            Name = Path.GetFileName(cleanPath),
                            Path = cleanPath,
                            CurrentSize = size,
                            MaxSize = size,
                            SizeSample = sizeSample,
                            CapacitySample = sizeSample,
                            DiskType = "ISO"
                        });
                    }
                    else
                    {
                        PerformanceSampleInfo sizeSample = new(PerformanceSampleState.NotSampled, default);
                        PerformanceSampleInfo capacitySample = sizeSample;
                        var (current, max, diskType) = GetDiskSizes(cleanPath, diskSettings.Read,
                            (size, capacity) => { sizeSample = size; capacitySample = capacity; });
                        vmInfo.Disks.Add(new VmDiskStatus
                        {
                            Name = Path.GetFileName(cleanPath),
                            Path = cleanPath,
                            CurrentSize = current,
                            MaxSize = max,
                            SizeSample = sizeSample,
                            CapacitySample = capacitySample,
                            DiskType = diskType
                        });
                    }
                }

                var memoryConfigurations = memList.Where(m => TryGetMemoryVmId(m.FullId, out var memoryId) && memoryId == vmGuid).ToArray();
                if (memoryConfigurations.Length != 1 || !double.IsFinite(memoryConfigurations[0].StartupRam)
                    || memoryConfigurations[0].StartupRam <= 0)
                    throw new InvalidOperationException(SR.Query_EffectiveMemoryConfigAmbiguous);
                double startupRam = memoryConfigurations[0].StartupRam;

                if (configMap.TryGetValue(vmGuidKey, out var config))
                {
                    vmInfo.Generation = config.Gen;
                    vmInfo.Version = config.Ver;
                }

                if (!configMap.ContainsKey(vmGuidKey))
                    throw new InvalidOperationException(SR.Query_VmConfigChangedDuringQuery);
                vmInfo.OsType = osTypes.TryGetValue(vmGuidKey, out var osType) ? osType : "Windows";
                vmInfo.CpuCount = s.Cpu;
                vmInfo.MemoryGiB = startupRam / 1024.0;
                vmInfo.TotalDiskSizeGiB = vmInfo.Disks.Sum(disk => disk.MaxSize / (1024.0 * 1024 * 1024));
                vmInfo.AssignedMemoryGiB = s.Memory.AssignedMiB / 1024.0;
                vmInfo.AssignedMemorySample = s.Memory.AssignedSample;
                vmInfo.GpuName = gpuMap.TryGetValue(vmGuidKey, out var gName) ? gName : null;
                vmInfo.HasGpuAssignment = gpuPresenceReliable ? gpuOwners.Contains(vmGuid) : null;
                // Model 不做 transient 状态机；只填 raw 字段（VM 层通过 Apply→SyncBackendData 处理）
                vmInfo.StateText = VmMapper.MapStateCodeToText(s.State);
                vmInfo.StateCode = s.State;
                vmInfo.RawUptime = TimeSpan.FromMilliseconds(s.Uptime);
                resultList.Add(vmInfo);
            }

            return new VmInventorySnapshot(resultList.OrderByDescending(x => x.IsRunning).ThenBy(x => x.Name).ToArray(), issues.AsReadOnly());
        }

        private sealed class InventoryReadException(ApiResponse result) : Exception(result.Error)
        { internal ApiResponse Result { get; } = result; }

        internal static void RequireInventoryRead<T>(ApiResponse<T> response, string component)
        {
            if (response.HasData) return;
            throw new InventoryReadException(ApiResponse.Fail(component + SR.Query_ReadFailedSuffix +
                (response.Success ? SR.Query_NoValidResult : response.Error), response.Code,
                response.ErrorSource, response.Exception, response.Success ? ApiErrorKind.OperationFailed : InventoryErrorKind(response, false)));
        }

        internal static void AddInventoryIssue<T>(List<VmQueryIssue> issues, ApiResponse<T> response, string component, bool optionalClass = false)
        {
            if (response.HasData) return;
            issues.Add(new(component, response.Success ? SR.Query_NoValidResult : response.Error,
                InventoryErrorKind(response, optionalClass), response.ErrorSource, response.Code));
        }

        private static ApiErrorKind InventoryErrorKind<T>(ApiResponse<T> response, bool optionalClass)
        {
            if (optionalClass && response.ErrorSource == ApiErrorSource.Wmi && response.Code == (int)ManagementStatus.InvalidClass)
                return ApiErrorKind.Unsupported;
            if (response.ErrorKind != ApiErrorKind.None && response.ErrorKind != ApiErrorKind.Unspecified) return response.ErrorKind;
            if (response.Exception is UnauthorizedAccessException or System.Security.SecurityException
                || response.ErrorSource == ApiErrorSource.Win32 && response.Code == 5
                || response.ErrorSource == ApiErrorSource.Wmi && response.Code == (int)ManagementStatus.AccessDenied)
                return ApiErrorKind.AccessDenied;
            return ApiErrorKind.OperationFailed;
        }
        // --- 私有辅助方法：磁盘与硬件映射 ---

        internal IReadOnlyDictionary<string, string> UpdateSwitchNameCache(bool success,
            IEnumerable<KeyValuePair<string, string>> switches)
        {
            lock (_switchCacheLock)
            {
                if (success)
                {
                    var fresh = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var pair in switches)
                        if (!string.IsNullOrEmpty(pair.Key)) fresh[pair.Key] = pair.Value;
                    _switchNameCache = fresh;
                }
                return _switchNameCache;
            }
        }

        private async Task<ApiResponse<Dictionary<string, string>>> GetHostVideoControllerMapAsync()
        {
            var resp = await WmiApi.QueryAsync(
                "SELECT Name, PNPDeviceID FROM Win32_VideoController",
                obj => new { Name = obj["Name"]?.ToString() ?? "", PnpId = obj["PNPDeviceID"]?.ToString() ?? "" },
                WmiScope.CimV2);

            if (!resp.Success) return ApiResponse<Dictionary<string, string>>.Fail(resp.Error, resp.Code,
                resp.ErrorSource, resp.Exception, resp.ErrorKind);
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (resp.Data != null)
                foreach (var item in resp.Data)
                {
                    string id = ExtractPciId(item.PnpId) ?? "";
                    if (!string.IsNullOrEmpty(id) && !map.ContainsKey(id))
                        map[id] = item.Name;
                }
            return ApiResponse<Dictionary<string, string>>.Ok(map);
        }

        // --- 私有辅助方法：字符串解析与格式化 ---

        private string? ExtractPciId(string input) =>
            string.IsNullOrEmpty(input) ? null :
            Regex.Match(input, @"(VEN_[0-9A-Z]{4}&DEV_[0-9A-Z]{4})", RegexOptions.IgnoreCase).Value.ToUpper();

        internal static string? NetworkDeviceKey(string? path)
        {
            var ids = Regex.Matches(path ?? "", @"[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}");
            return ids.Count >= 2 ? $"{ids[0].Value}/{ids[1].Value}".ToUpperInvariant() : null;
        }

        private string? ExtractFirstGuid(string input) =>
            string.IsNullOrEmpty(input) ? null :
            Regex.Match(input, @"[0-9A-Fa-f]{8}-([0-9A-Fa-f]{4}-){3}[0-9A-Fa-f]{12}").Value.ToUpper();

        private static string FormatMac(string raw) =>
            string.IsNullOrEmpty(raw) ? "" :
            Regex.Replace(raw.Replace(":", "").Replace("-", ""), "(.{2})", "$1:").TrimEnd(':').ToUpperInvariant();   // 冒号分隔，与 MacAddress.Format 统一（实时刷新与网络页一致）
    }
}
