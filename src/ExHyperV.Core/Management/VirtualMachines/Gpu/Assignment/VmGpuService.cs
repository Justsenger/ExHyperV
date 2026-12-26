using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.Json;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services
{
    /// <summary>虚拟 GPU 分配及来宾驱动部署入口。单项方法提供底层能力；需要分步确认的完整流程使用 GpuDeploymentSession。</summary>
    public partial class VmGpuService
    {
        /// <summary>建立 GPU 服务，复用传入的虚拟机查询服务。</summary>
        /// <param name="queryService">用于虚拟机身份和来宾网络等查询的服务（保留公开构造签名兼容）。</param>
        public VmGpuService(VmQueryService queryService)
        {
            _ = queryService;
        }

        private sealed class VmDiskTarget
        {
            public bool IsPhysical { get; set; }
            public string Path { get; set; } = string.Empty;
            public int PhysicalDiskNumber { get; set; }
        }

        private readonly record struct VmGpuPartitionEntry(string AdapterId, string InstancePath, string? ChannelGuid);

        #region 硬件信息与虚拟机查询
        /// <summary>按稳定身份读取虚拟机 GPU 分配；查询失败不伪装为空清单。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <returns>分配记录或查询错误，缺少宿主显示信息时仍保留设备身份。</returns>
        /// <remarks>旧宿主缺少 HostResource 时，会用第一张可分区 GPU（优先 \GPUPARAV）补充候选信息。精确关联使用 VmGpuFields 查询，并检查字段状态。</remarks>
        public async Task<ApiResponse<IReadOnlyList<VmGpuAssignment>>> GetVmGpuAssignmentsAsync(Guid vmId)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId, detail: true);
            if (vmId == Guid.Empty) return ApiResponse<IReadOnlyList<VmGpuAssignment>>.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
            try
            {
                var adapters = await TryGetVmGpuAdaptersAsync(vmId);
                if (!adapters.Success) return ApiResponse<IReadOnlyList<VmGpuAssignment>>.Fail(SR.Gpu_VirtualAdaptersReadFailed);
                if (adapters.Adapters.Count == 0)
                    return ApiResponse<IReadOnlyList<VmGpuAssignment>>.Ok(Array.Empty<VmGpuAssignment>());
                var hostGpusTask = HostGpuService.ReadHostGpusAsync();
                var metaTask = VmMetadataService.ReadAsync(vmId);
                await Task.WhenAll(hostGpusTask, metaTask);
                var hostGpus = await hostGpusTask;
                var metaResult = await metaTask;
                Dictionary<string, string>? guestDriverVersions = null;
                Dictionary<string, GpuDeviceKind>? recordedDeviceKinds = null;
                if (metaResult.HasData)
                {
                    try { guestDriverVersions = VmMetadataService.ParseGpuDriversMap(metaResult.Data); }
                    catch (Exception ex) when (ex is InvalidDataException or JsonException)
                    {
                        CoreDiagnostics.Report("GpuDriverMetadataMalformed", error: ex, vmId: vmId);
                    }
                    try { recordedDeviceKinds = VmMetadataService.ParseGpuDeviceKindsMap(metaResult.Data); }
                    catch (Exception ex) when (ex is InvalidDataException or JsonException)
                    {
                        CoreDiagnostics.Report("GpuDeviceKindsMetadataMalformed", error: ex, vmId: vmId);
                    }
                }
                return ApiResponse<IReadOnlyList<VmGpuAssignment>>.Ok(
                    BuildGpuAssignments(adapters.Adapters, hostGpus, guestDriverVersions, recordedDeviceKinds).AsReadOnly());
            }
            catch (Exception ex) { return ApiResponse<IReadOnlyList<VmGpuAssignment>>.Fail(ex.Message, exception: ex); }
        }

        private static bool ContainsNormalizedDeviceId(string haystack, string needle)
        {
            if (string.IsNullOrEmpty(needle) || needle.Length > haystack.Length) return false;
            int offset = 0;
            while (offset <= haystack.Length - needle.Length)
            {
                int idx = haystack.IndexOf(needle, offset, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) return false;
                bool leftOk = idx == 0 || !char.IsLetterOrDigit(haystack[idx - 1]);
                int end = idx + needle.Length;
                bool rightOk = end == haystack.Length || !char.IsLetterOrDigit(haystack[end]);
                if (leftOk && rightOk) return true;
                offset = idx + 1;
            }
            return false;
        }

        internal static List<VmGpuAssignment> BuildGpuAssignments(
            IReadOnlyList<(string Id, string InstancePath)> adapters,
            IReadOnlyList<HostGpuInfo> hostGpus,
            IReadOnlyDictionary<string, string>? guestDriverVersions = null,
            IReadOnlyDictionary<string, GpuDeviceKind>? recordedDeviceKinds = null)
        {
            var assignments = new List<VmGpuAssignment>();
            foreach (var adapter in adapters)
            {
                string adapterNormalized = NormalizeAssignmentDeviceId(adapter.InstancePath);
                var matchedHostGpu = string.IsNullOrEmpty(adapterNormalized)
                    ? null
                    : hostGpus.FirstOrDefault(h =>
                          !string.IsNullOrEmpty(h.InstanceId) &&
                          string.Equals(NormalizeAssignmentDeviceId(h.InstanceId), adapterNormalized, StringComparison.OrdinalIgnoreCase))
                      ?? hostGpus.FirstOrDefault(h =>
                          !string.IsNullOrEmpty(h.InstanceId) &&
                          ContainsNormalizedDeviceId(adapterNormalized, NormalizeAssignmentDeviceId(h.InstanceId)));

                var assignment = new VmGpuAssignment { AdapterId = adapter.Id };
                if (matchedHostGpu != null)
                {
                    assignment.HostDeviceInstanceId = matchedHostGpu.InstanceId;
                    assignment.DeviceKind = matchedHostGpu.DeviceKind;
                    assignment.Name = matchedHostGpu.Name;
                    assignment.Manu = matchedHostGpu.Manu;
                    assignment.Vendor = matchedHostGpu.Vendor;
                    assignment.DriverVersion = matchedHostGpu.DriverVersion;
                    assignment.MemoryBytes = matchedHostGpu.MemoryBytes;
                    assignment.SharedSystemMemoryBytes = matchedHostGpu.SharedSystemMemoryBytes;
                    assignment.PartitionableGpuPath = matchedHostGpu.PartitionableGpuPath;
                }
                else
                {
                    assignment.Name = "Unknown Device";
                    assignment.Manu = "Default";
                    if (recordedDeviceKinds != null && recordedDeviceKinds.Count > 0)
                    {
                        string adapterKey = VmMetadataService.NormalizeGpuDriverKey(adapter.InstancePath);
                        if (!string.IsNullOrEmpty(adapterKey) && recordedDeviceKinds.TryGetValue(adapterKey, out GpuDeviceKind recordedKind))
                            assignment.DeviceKind = recordedKind;
                    }
                }

                if (guestDriverVersions != null && guestDriverVersions.Count > 0)
                {
                    string hostKey = VmMetadataService.NormalizeGpuDriverKey(matchedHostGpu?.InstanceId ?? string.Empty);
                    string adapterKey = VmMetadataService.NormalizeGpuDriverKey(adapter.InstancePath);
                    string? recordedVersion = null;
                    if (!string.IsNullOrEmpty(hostKey) && guestDriverVersions.TryGetValue(hostKey, out string? v1))
                        recordedVersion = v1;
                    else if (!string.IsNullOrEmpty(adapterKey) && guestDriverVersions.TryGetValue(adapterKey, out string? v2))
                        recordedVersion = v2;

                    assignment.GuestDriverVersion = recordedVersion;
                }

                assignments.Add(assignment);
            }
            return assignments;
        }

        // Assignment matching uses GpuDeviceId.NormalizeCompact (invariant uppercase, separator-insensitive).
        private static string NormalizeAssignmentDeviceId(string deviceId) => GpuDeviceId.NormalizeCompact(deviceId);

        /// <summary>查询虚拟 GPU 适配器并保留成功标记，区分无设备和查询失败。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <param name="allowDisplayFallback">是否允许读取资源池首项（优先 \GPUPARAV）作为显示候选。</param>
        /// <returns>Success 表示查询成功，Adapters 为 Id 与 InstancePath 列表，失败时为空。</returns>
        internal async Task<(bool Success, List<(string Id, string InstancePath)> Adapters)> TryGetVmGpuAdaptersAsync(Guid vmId, bool allowDisplayFallback = true)
        {
            var raw = await TryReadVmGpuPartitionSettingsAsync(vmId, allowDisplayFallback, singlePoolFallbackOnly: false);
            if (!raw.Success) return (false, new List<(string Id, string InstancePath)>());
            var list = new List<(string Id, string InstancePath)>(raw.Entries.Count);
            foreach (var entry in raw.Entries)
            {
                if (string.IsNullOrEmpty(entry.AdapterId))
                {
                    if (!allowDisplayFallback) return (false, []);
                    continue;
                }
                list.Add((entry.AdapterId, entry.InstancePath));
            }
            return (true, list);
        }

        internal async Task<Dictionary<string, Queue<string>>> TryQueryVmGpuPartitionChannelsAsync(Guid vmId)
        {
            var map = new Dictionary<string, Queue<string>>(StringComparer.OrdinalIgnoreCase);
            if (vmId == Guid.Empty)
                return map;

            var raw = await TryReadVmGpuPartitionSettingsAsync(vmId, allowDisplayFallback: true, singlePoolFallbackOnly: true);
            if (!raw.Success)
                return map;

            foreach (var entry in raw.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.InstancePath) || string.IsNullOrWhiteSpace(entry.ChannelGuid))
                    continue;

                string normKey = NormalizeAssignmentDeviceId(entry.InstancePath);
                if (string.IsNullOrEmpty(normKey))
                    continue;

                if (!map.TryGetValue(normKey, out Queue<string>? queue))
                {
                    queue = new Queue<string>();
                    map[normKey] = queue;
                }
                queue.Enqueue(entry.ChannelGuid);
            }

            return map;
        }

        private static async Task<(bool Success, List<VmGpuPartitionEntry> Entries)> TryReadVmGpuPartitionSettingsAsync(
            Guid vmId,
            bool allowDisplayFallback,
            bool singlePoolFallbackOnly)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId, detail: true);
            var entries = new List<VmGpuPartitionEntry>();
            try
            {
                string fallbackGpu = string.Empty;
                if (allowDisplayFallback)
                {
                    var pool = await WmiApi.QueryAsync("SELECT Name FROM Msvm_PartitionableGpu", obj => obj["Name"] as string ?? string.Empty);
                    if (!pool.Success)
                    {
                        if (!singlePoolFallbackOnly) return (false, entries);
                    }
                    else if (pool.HasData)
                    {
                        var deduped = GpuDeviceId.IndexPartitionablePool(pool.Data).Values.ToArray();
                        fallbackGpu = singlePoolFallbackOnly
                            ? (deduped.Length == 1 ? deduped[0] : string.Empty)
                            : (deduped.FirstOrDefault(GpuDeviceId.IsGpuParavPath) ?? deduped.FirstOrDefault() ?? string.Empty);
                    }
                }

                var scope = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
                string query = $"SELECT * FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(vmId)}";
                using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(query));
                using var vmCollection = searcher.Get();
                using var computerSystem = VmGpuPartitionHotSwap.FirstOrDefaultDisposingRest(vmCollection);
                if (computerSystem == null) return (false, entries);

                using var relatedSettings = computerSystem.GetRelated(
                    "Msvm_VirtualSystemSettingData",
                    "Msvm_SettingsDefineState",
                    null, null, null, null, false, null);
                using var virtualSystemSetting = VmGpuPartitionHotSwap.FirstOrDefaultDisposingRest(relatedSettings);
                if (virtualSystemSetting == null) return (false, entries);

                using var gpuSettingsCollection = virtualSystemSetting.GetRelated(
                    "Msvm_GpuPartitionSettingData",
                    "Msvm_VirtualSystemSettingDataComponent",
                    null, null, null, null, false, null);

                foreach (ManagementObject gpuSetting in gpuSettingsCollection)
                {
                    using (gpuSetting)
                    {
                        string adapterId = gpuSetting["InstanceID"]?.ToString() ?? string.Empty;
                        string instancePath = string.Empty;

                        string[]? hostResources = gpuSetting.HasProperty("HostResource") ? gpuSetting["HostResource"] as string[] : null;
                        if (hostResources is { Length: 1 })
                        {
                            try
                            {
                                using var partitionableGpu = new ManagementObject(hostResources[0]);
                                partitionableGpu.Get();
                                instancePath = partitionableGpu["Name"]?.ToString() ?? string.Empty;
                            }
                            catch (Exception diagnosticError)
                            {
                                CoreDiagnostics.Report("PartitionableGpuLookupFailed", error: diagnosticError);
                            }
                        }

                        if (string.IsNullOrWhiteSpace(instancePath) || instancePath.Contains("Unknown", StringComparison.OrdinalIgnoreCase))
                            instancePath = allowDisplayFallback ? fallbackGpu : string.Empty;

                        string? channelGuid = null;
                        string[]? vsIds = gpuSetting.HasProperty("VirtualSystemIdentifiers")
                            ? gpuSetting["VirtualSystemIdentifiers"] as string[]
                            : null;
                        if (vsIds is { Length: > 0 } && Guid.TryParse(vsIds[0]?.Trim(), out Guid parsedChannel))
                            channelGuid = parsedChannel.ToString("D");

                        entries.Add(new VmGpuPartitionEntry(adapterId, instancePath, channelGuid));
                    }
                }
            }
            catch (Exception ex)
            {
                CoreDiagnostics.Report(singlePoolFallbackOnly ? "VmGpuChannelQueryFailed" : "GpuWmiQueryFailed", error: ex);
                return (false, new List<VmGpuPartitionEntry>());
            }
            return (true, entries);
        }
        #endregion

        #region 虚拟机状态与控制管理
        /// <summary>检查来宾缓存控制及高位 MMIO 是否满足当前 GPU 配置要求。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <returns>数据为 true 表示满足条件，false 表示需要配置；读取错误为失败响应。</returns>
        public async Task<ApiResponse<bool>> CheckVmForGpuAsync(Guid vmId)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId, detail: true);
            try
            {
                var r = await WmiApi.QueryFirstAsync(
                    $"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
                    obj => (
                        LowMmioMb: Convert.ToUInt64(obj["LowMmioGapSize"] ?? 0),
                        HighMmioMb: Convert.ToUInt64(obj["HighMmioGapSize"] ?? 0),
                        Cache: Convert.ToBoolean(obj["GuestControlledCacheTypes"] ?? false),
                        Generation: (obj["VirtualSystemSubType"]?.ToString() ?? string.Empty) == "Microsoft:Hyper-V:SubType:1" ? 1 : 2,
                        ConfigVersion: Version.TryParse(obj["Version"]?.ToString(), out var parsed) ? parsed : null,
                        IsIsolated: (obj.TryGet<bool>("GuestStateIsolationEnabled") ?? false)
                            || (obj.TryGet<ushort>("GuestStateIsolationType") is > 0)));

                if (!r.HasData) return ApiResponse<bool>.Fail(r.Success ? SR.Gpu_VmConfigNotFound : r.Error, r.Code, r.ErrorSource, r.Exception, r.Success ? ApiErrorKind.NotFound : r.ErrorKind);

                var plan = await VmMmioService.ResolveEffectiveMmioPlanAsync(vmId, r.Data.Generation, r.Data.ConfigVersion, r.Data.IsIsolated);
                ulong targetMb = plan?.HighSizeMiB ?? VmMmioService.DefaultHighSizeMiB;
                return ApiResponse<bool>.Ok(VmMmioService.IsGpuMmioReady(r.Data.Cache, r.Data.LowMmioMb, r.Data.HighMmioMb, targetMb));
            }
            catch (Exception ex) { return ApiResponse<bool>.Fail(ex.Message, exception: ex); }
        }

        /// <summary>配置 GPU 所需的来宾缓存控制和 MMIO 空间。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <returns>配置执行结果；已完成的探测和电源变化会保留。</returns>
        /// <remarks>可能复用宿主 MMIO 检测结果；没有结果时，检测可能启动并强制关闭目标虚拟机。调用完整部署流程可在 Core 的确认步骤后执行这些操作。</remarks>
        /// <editentry label="配置 GPU 所需环境" category="GPU"/>
        public async Task<ApiResponse> OptimizeVmForGpuAsync(Guid vmId)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId);
            return await VmMmioService.ConfigureMmioAsync(vmId);
        }
        #endregion

        #region 磁盘与分区操作
        /// <summary>在目标虚拟机关闭时扫描磁盘分区，并恢复扫描前的宿主磁盘状态。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <param name="cancellationToken">等待资源锁及磁盘之间检查取消；已开始的磁盘操作完成恢复后才返回。</param>
        /// <returns>分区、扫描错误和独立的恢复错误；失败时分区可能不完整。</returns>
        /// <remarks>同磁盘或映像的 Core 操作跨进程排队，锁覆盖原状态读取、扫描及恢复。借用已有挂载，本次新增挂载在结束后卸载；核对磁盘身份后恢复原状态，并覆盖期间的外部修改。</remarks>
        public async Task<VmPartitionScanResult> ScanVmPartitionsAsync(Guid vmId, CancellationToken cancellationToken = default)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId, detail: true);
            if (cancellationToken.IsCancellationRequested) return new([], [], [], true);
            if (vmId == Guid.Empty) return new([], [SR.Common_VmGuidRequired], []);
            var state = await VmConfigurationState.ReadAsync(vmId);
            if (!state.HasData || !state.Data!.IsPoweredOff)
                return new([], [state.Success ? SR.Gpu_VmMustBeOffForPartitionScan : state.Error], []);
            var storage = await VmStorageService.GetVmStorageItemsAsync(vmId);
            if (!storage.HasData) return new([], [storage.Error], []);
            var targets = storage.Data!.Where(IsEligibleGpuDiskAttachment).Select(i => new VmDiskTarget
            {
                IsPhysical = i.DiskType == "Physical",
                Path = i.PathOrDiskNumber,
                PhysicalDiskNumber = i.DiskNumber
            }).ToArray();
            var partitions = new List<DiskPartitionInfo>();
            var errors = new List<string>();
            var cleanup = new List<string>();
            bool outcomeUnknown = false;
            foreach (var target in targets)
            {
                if (cancellationToken.IsCancellationRequested) break;
                string label = target.IsPhysical ? SR.Gpu_DiskLabel(target.PhysicalDiskNumber) : target.Path;
                async Task ReadPartitionsAsync(int number, HostDiskSnapshot? original)
                {
                    string? image = target.IsPhysical ? null : HostDiskResource.Image(target.Path);
                    string? parent = null;
                    if (!target.IsPhysical && Path.GetExtension(target.Path).Equals(".avhdx", StringComparison.OrdinalIgnoreCase))
                    {
                        var result = await HostVirtualDiskMetadata.ReadParentPathAsync(target.Path);
                        if (result.HasData && !string.IsNullOrWhiteSpace(result.Data))
                            parent = HostDiskResource.Image(result.Data);
                    }
                    var entries = await ReadMountedGpuPartitionsAsync(number, cancellationToken);
                    foreach (var partition in entries)
                    {
                        if (partition.IsBitLocker && await IsMountedBitLockerVolumeUnlockedAsync(number, partition.PartitionNumber))
                        {
                            // Windows 11 24H2+ Clear-Key Device Encryption writes "-FVE-FS-" at sector 0 while keeping ProtectionStatus=Off;
                            // fvevol.sys transparently unlocks the volume on mount and exposes standard read/write NTFS.
                            partition.IsBitLocker = false;
                        }
                        partition.DiskPath = target.IsPhysical ? target.PhysicalDiskNumber.ToString() : target.Path;
                        partition.DiskDisplayName = target.IsPhysical ? label : Path.GetFileName(target.Path);
                        partition.IsPhysicalDisk = target.IsPhysical;
                        partition.ScannedVmId = vmId;
                        partition.ScannedDiskPath = partition.DiskPath;
                        partition.ScannedPhysical = target.IsPhysical;
                        partition.ScannedDiskIdentity = original;
                        partition.ScannedImageIdentity = image;
                        partition.ScannedParentIdentity = parent;
                        partitions.Add(partition);
                    }
                }
                try
                {
                    if (target.IsPhysical)
                    {
                        await HostDiskService.WithDiskLockAsync(target.PhysicalDiskNumber, async () =>
                        {
                            HostDiskSnapshot? original = null;
                            bool changed = false;
                            bool mutationUnknown = false;
                            try
                            {
                                await VerifyDiskTargetAsync(vmId, target);
                                var snapshot = await HostDiskService.ReadDiskSnapshotAsync(target.PhysicalDiskNumber);
                                if (!snapshot.HasData) throw new IOException(snapshot.Success ? SR.Gpu_DiskStateReadFailed : snapshot.Error);
                                original = snapshot.Data!;
                                if (original.IsSystem || original.IsBoot || !original.SameDevice(original))
                                    throw new InvalidOperationException(SR.Gpu_DiskNotEligibleForScan);
                                GpuDiskRecovery.DiskState(vmId, original);
                                changed = true;
                                var readOnly = await HostDiskService.SetDiskReadOnlyCoreAsync(original.Number, true);
                                OperationOutcomeUnknownException.ThrowIfUnknown(readOnly);
                                if (!readOnly.Success) throw new IOException(readOnly.Error);
                                var online = await HostDiskService.SetDiskOfflineStatusCoreAsync(original.Number, false);
                                OperationOutcomeUnknownException.ThrowIfUnknown(online);
                                if (!online.Success) throw new IOException(online.Error);
                                await ReadPartitionsAsync(original.Number, original);
                                return true;
                            }
                            catch (OperationOutcomeUnknownException error)
                            {
                                mutationUnknown = outcomeUnknown = true;
                                cleanup.Add(SR.Gpu_OperationUnconfirmedRecoverySkipped(label, error.Message));
                                throw;
                            }
                            finally
                            {
                                if (changed && original != null && !mutationUnknown)
                                {
                                    try
                                    {
                                        var restored = await HostDiskService.RestoreDiskCoreAsync(original);
                                        outcomeUnknown |= restored.ErrorKind == ApiErrorKind.OutcomeUnknown;
                                        if (!restored.Success) cleanup.Add($"{label}: {restored.Error}");
                                    }
                                    catch (Exception ex) { cleanup.Add($"{label}: {ex.Message}"); }
                                }
                            }
                        }, cancellationToken);
                    }
                    else
                    {
                        await WithTemporaryImageAsync(vmId, target, true, async number =>
                        {
                            await ReadPartitionsAsync(number, null);
                            return true;
                        }, error =>
                        {
                            outcomeUnknown |= error.ErrorKind == ApiErrorKind.OutcomeUnknown;
                            cleanup.Add($"{label}: {error.Error}");
                        }, cancellationToken);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
                catch (OperationOutcomeUnknownException ex) { outcomeUnknown = true; errors.Add($"{label}: {ex.Message}"); }
                catch (Exception ex) { errors.Add($"{label}: {ex.Message}"); }
                if (cleanup.Count > 0 || outcomeUnknown) break;
            }
            return new(partitions.AsReadOnly(), errors.AsReadOnly(), cleanup.AsReadOnly(), cancellationToken.IsCancellationRequested)
            { OutcomeUnknown = outcomeUnknown };
        }

        private static async Task<List<DiskPartitionInfo>> ReadMountedGpuPartitionsAsync(int diskNumber, CancellationToken token)
        {
            // The storage provider can expose the disk number before the new disk is ready for reads.
            for (int retry = 0; ; retry++)
            {
                token.ThrowIfCancellationRequested();
                var entries = new DiskParser().GetPartitions($@"\\.\PhysicalDrive{diskNumber}").ToList();
                if (entries.Count != 0 || retry == 2) return entries;
                await Task.Delay(150 << retry, token);
            }
        }

        private static async Task<bool> IsMountedBitLockerVolumeUnlockedAsync(int diskNumber, int partitionNumber)
        {
            for (int retry = 0; ; retry++)
            {
                if (await TryReadUnlockedVolumeAsync(diskNumber, partitionNumber)) return true;
                if (retry == 3) return false;
                await Task.Delay(150 << retry);
            }
        }

        private static async Task<bool> TryReadUnlockedVolumeAsync(int diskNumber, int partitionNumber)
        {
            try
            {
                var accessResp = await WmiApi.QueryCimAsync(
                    $"SELECT AccessPaths FROM MSFT_Partition WHERE DiskNumber={diskNumber} AND PartitionNumber={partitionNumber}",
                    row => row["AccessPaths"] as string[] ?? [],
                    WmiScope.Storage);
                if (!accessResp.HasData || accessResp.Data.Count != 1)
                    return false;

                var paths = accessResp.Data[0]
                    .Where(p => p.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase))
                    .Select(p => p.TrimEnd('\\') + "\\")
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (paths.Length != 1) return false;
                string volumeGuidPath = paths[0];

                Span<char> fsName = stackalloc char[64];
                if (!GetVolumeInformationW(volumeGuidPath, default, 0, out _, out _, out _, fsName, (uint)fsName.Length))
                    return false;

                return NativeText.UntilNull(fsName).Equals("NTFS", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetVolumeInformationW(
            string lpRootPathName,
            Span<char> lpVolumeNameBuffer,
            uint nVolumeNameSize,
            out uint lpVolumeSerialNumber,
            out uint lpMaximumComponentLength,
            out uint lpFileSystemFlags,
            Span<char> lpFileSystemNameBuffer,
            uint nFileSystemNameSize);

        internal static bool IsEligibleGpuDiskAttachment(VmStorageAttachment item)
            => item.DriveType == "HardDisk"
               && !item.IsPassthroughStale
               && (item.DiskType != "Physical" || item.DiskNumber >= 0);

        private static async Task VerifyDiskTargetAsync(Guid vmId, VmDiskTarget target)
        {
            var state = await VmConfigurationState.ReadAsync(vmId);
            if (!state.HasData || !state.Data!.IsPoweredOff)
                throw new InvalidOperationException(SR.Gpu_VmNotOffDiskOperationStopped);
            var storage = await VmStorageService.GetVmStorageItemsAsync(vmId);
            if (!storage.HasData) throw new IOException(storage.Error);
            if (!storage.Data!.Any(item => IsEligibleGpuDiskAttachment(item) &&
                (item.DiskType == "Physical") == target.IsPhysical &&
                (target.IsPhysical ? item.DiskNumber == target.PhysicalDiskNumber :
                    string.Equals(item.PathOrDiskNumber, target.Path, StringComparison.OrdinalIgnoreCase))))
                throw new InvalidOperationException(SR.Gpu_DiskNotOwnedByTargetVm);
        }

        private static Task<T> WithTemporaryImageAsync<T>(Guid vmId, VmDiskTarget target, bool readOnly,
            Func<int, Task<T>> action, Action<ApiResponse> reportCleanup, CancellationToken cancellationToken = default)
            => HostDiskService.WithImageLockAsync(target.Path, async () =>
            {
                await VerifyDiskTargetAsync(vmId, target);
                var recordMount = await GpuDiskRecovery.ImageAsync(vmId, target.Path);
                HostDiskMountResult? mount = null;
                bool cleanupAttempted = false;
                bool actionUnknown = false;
                bool retainForStuckHive = false;
                async Task<bool> ReleaseAsync()
                {
                    cleanupAttempted = true;
                    if (actionUnknown)
                    {
                        reportCleanup(ApiResponse.Fail(SR.Gpu_ImageOperationUnconfirmedMountHeld, kind: ApiErrorKind.OutcomeUnknown));
                        return false;
                    }
                    if (retainForStuckHive)
                    {
                        reportCleanup(ApiResponse.Fail(SR.Gpu_OfflineRegistryUnloadPendingMountHeld, kind: ApiErrorKind.CleanupRequired));
                        return false;
                    }
                    try
                    {
                        var released = await HostDiskService.ReleaseScanMountAsync(mount!,
                            path => HostDiskService.DismountVhdxCoreAsync(path, mount!.DiskNumber));
                        if (!released.Success) reportCleanup(released);
                    }
                    catch (Exception error) { reportCleanup(ApiResponse.Fail(error.Message, exception: error, kind: ApiErrorKind.CleanupRequired)); }
                    return true;
                }
                try
                {
                    mount = await HostDiskService.MountVhdxCoreAsync(target.Path, readOnly, cancellationToken);
                    recordMount(mount);
                    if (mount.RequiresInspection)
                        throw new OperationOutcomeUnknownException(ApiResponse.Fail(mount.Error, kind: ApiErrorKind.OutcomeUnknown));
                    if (!mount.Success) throw new IOException(mount.Error);
                    return await HostDiskService.WithDiskLockAsync(mount.DiskNumber!.Value, async () =>
                    {
                        try
                        {
                            var current = await HostDiskService.ReadImageAsync(target.Path);
                            if (!current.HasData || !current.Data!.Attached || current.Data.Number != mount.DiskNumber)
                                throw new IOException(SR.Gpu_MountedImageIdentityChangedWaiting);
                            return await action(mount.DiskNumber.Value);
                        }
                        catch (OperationOutcomeUnknownException) { actionUnknown = true; throw; }
                        catch (OfflineHiveStillMountedException) { retainForStuckHive = true; throw; }
                        finally { await ReleaseAsync(); }
                    }, cancellationToken);
                }
                finally
                {
                    if (mount != null && !cleanupAttempted)
                    {
                        try
                        {
                            if (mount.DiskNumber.HasValue)
                                await HostDiskService.WithDiskLockAsync(mount.DiskNumber.Value, ReleaseAsync);
                            else await ReleaseAsync();
                        }
                        catch (Exception error) { reportCleanup(ApiResponse.Fail(error.Message, exception: error, kind: ApiErrorKind.CleanupRequired)); }
                    }
                }
            }, cancellationToken);
        #endregion

        #region GPU 分配与解绑
        /// <summary>评估为虚拟机分配或移除 GPU 分区的修改条件。</summary>
        /// <param name="state">查询得到的虚拟机电源状态。</param>
        /// <returns>虚拟机处于关机或运行状态时允许分配或移除 GPU 分区，否则返回原因及需要的电源状态。</returns>
        public static VmModificationCondition GetPartitionModificationCondition(VmState state)
            => VmModificationCondition.PoweredOffOrRunning(state);

        /// <summary>为虚拟机分配所选宿主 GPU 的分区，执行前重新解析当前可分区资源。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <param name="gpu">GetHostGpusAsync 返回的宿主 GPU，按其 PnP 设备身份重新查询。</param>
        /// <returns>添加和后续验证结果；验证失败时已创建的适配器可能保留。</returns>
        /// <remarks>创建结果或归属待确认时返回 OutcomeUnknown；确认失败且留有本次设备时返回 CleanupRequired。分步核对及清理使用 GpuDeploymentSession。</remarks>
        /// <editentry label="分配 GPU 分区" category="GPU"/>
        public async Task<ApiResponse> AssignGpuPartitionAsync(Guid vmId, HostGpuInfo gpu)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId);
            if (vmId == Guid.Empty) return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
            ArgumentNullException.ThrowIfNull(gpu);
            var hosts = await HostGpuService.GetHostGpusAsync();
            if (!hosts.HasData) return ApiResponse.FromFailure(hosts);
            var current = hosts.Data!.FirstOrDefault(item => string.Equals(item.InstanceId, gpu.InstanceId, StringComparison.OrdinalIgnoreCase));
            if (current is null || string.IsNullOrEmpty(current.PartitionableGpuPath))
                return ApiResponse.Fail(SR.Error_Gpu_NoPartition, kind: ApiErrorKind.NotFound);
            return (await AssignGpuPartitionWithOwnershipAsync(vmId, current.PartitionableGpuPath)).Response;
        }

        /// <summary>为虚拟机新增绑定指定宿主 GPU 的分区适配器，并进行后续查询验证。</summary>
        internal async Task<GpuAssignmentAttempt> AssignGpuPartitionWithOwnershipAsync(Guid vmId, string gpuInstancePath, WmiCreationTrace? trace = null)
        {
            try
            {
                return await HostResourceLock.RunAsync(VmSettingsWriteLock.Resource(vmId),
                    () => AssignUnderLockAsync(vmId, gpuInstancePath, trace));
            }
            catch (CoreOperationException error) { return new(error.Result); }
            catch (AbandonedMutexException error)
            {
                return new(ApiResponse.Fail(SR.Infra_VmSettingsPreviousOperationAbnormal,
                    exception: error, kind: ApiErrorKind.Conflict));
            }
            catch (Exception error)
            {
                var failure = ApiFailure.From(error);
                return new(ApiResponse.Fail(failure.Message, failure.Code, failure.Source, error, failure.Kind));
            }
        }

        private async Task<GpuAssignmentAttempt> AssignUnderLockAsync(Guid vmId, string gpuInstancePath, WmiCreationTrace? trace)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId);
            DiagnosticScope.Target(ResourceKind.Device, gpuInstancePath);
            bool ownershipUncertain = false;
            try
            {
                var vmState = await VmConfigurationState.ReadAsync(vmId).ConfigureAwait(false);
                if (!vmState.HasData)
                    return new(vmState.Success
                        ? ApiResponse.Fail(SR.Error_Vm_NotFound(vmId), kind: ApiErrorKind.NotFound)
                        : ApiResponse.FromFailure(vmState));
                var condition = GetPartitionModificationCondition(vmState.Data.State);
                if (!condition.CanModify)
                    return new(condition.ToResponse());

                var gpuResp = await WmiApi.QueryAsync(
                    "SELECT * FROM Msvm_PartitionableGpu",
                    obj => new { WmiPath = obj.Path.Path, Name = obj["Name"]?.ToString() ?? "" });
                if (!gpuResp.HasData) return new(ApiResponse.Fail(SR.Error_Gpu_NoPartition));
                var matched = gpuResp.Data.FirstOrDefault(g =>
                    string.Equals(g.Name, gpuInstancePath, StringComparison.OrdinalIgnoreCase));
                if (matched == null) return new(ApiResponse.Fail(SR.Error_Gpu_NoPartition));
                string gpuWmiPath = matched.WmiPath;

                var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
                using var template = VmGpuPartitionHotSwap.FindDefaultPartitionTemplate(ms);
                if (template == null) return new(ApiResponse.Fail(SR.Error_Gpu_NoPartition));

                template["InstanceID"] = null;
                template["HostResource"] = new string[] { gpuWmiPath };
                string gpuXml = template.GetText(TextFormat.CimDtd20);

                var vmSettingResp = await WmiApi.QueryFirstAsync(
                    $"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
                    obj => obj.Path.Path);
                if (!vmSettingResp.HasData) return new(ApiResponse.Fail(SR.Error_Vm_GetSettings));

                var aligned = await VmMemoryService.AlignDynamicMemoryMinimumToStartupIfNeededAsync(vmId).ConfigureAwait(false);
                if (!aligned.Success) return new(aligned);

                ownershipUncertain = true;
                var result = await WmiApi.InvokeCreationAsync(
                    "SELECT * FROM Msvm_VirtualSystemManagementService",
                    "AddResourceSettings",
                    "Msvm_GpuPartitionSettingData",
                    p =>
                    {
                        p["AffectedConfiguration"] = vmSettingResp.Data;
                        p["ResourceSettings"] = new string[] { gpuXml };
                    }, trace: trace);

                return await ResolveAssignmentReceiptAsync(vmId, result);
            }
            catch (Exception ex)
            {
                return new(ApiResponse.Fail(ex.Message, exception: ex,
                    kind: ownershipUncertain ? ApiErrorKind.OutcomeUnknown : ApiErrorKind.OperationFailed),
                    CreatedAdapterId: null, OwnershipUncertain: ownershipUncertain);
            }
        }

        internal async Task<GpuAssignmentAttempt> ReconcileAssignmentAsync(Guid vmId, WmiCreationTrace trace)
            => await ResolveAssignmentReceiptAsync(vmId, await WmiApi.ObserveCreationAsync(trace));

        private async Task<GpuAssignmentAttempt> ResolveAssignmentReceiptAsync(Guid vmId, WmiCreationResult result)
        {
            bool ownershipUncertain = result.OutcomeUnknown;
            string? createdAdapterId = null;
            try
            {
                var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
                var paths = result.CreatedPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (paths.Length == 0 && !result.Response.Success && !result.OutcomeUnknown)
                    return new(result.Response);
                if (paths.Length != 1)
                    return new(ApiResponse.Fail(result.Response.Success ? SR.Warn_Gpu_RollbackAdapterNotIdentified : result.Response.Error,
                        result.Response.Code, result.Response.ErrorSource, result.Response.Exception, ApiErrorKind.OutcomeUnknown),
                        OwnershipUncertain: true);

                var path = new ManagementPath(paths[0]);
                if (!string.Equals(path.ClassName, "Msvm_GpuPartitionSettingData", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(SR.Warn_Gpu_RollbackAdapterNotIdentified);
                using var created = new ManagementObject(ms, path, null);
                created.Get();
                string adapterId = created["InstanceID"]?.ToString() ?? "";
                var currentAdapters = await TryGetVmGpuAdaptersAsync(vmId, allowDisplayFallback: false);
                if (!currentAdapters.Success || string.IsNullOrWhiteSpace(adapterId)
                    || !currentAdapters.Adapters.Any(adapter => string.Equals(adapter.Id, adapterId, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(SR.Warn_Gpu_RollbackAdapterNotIdentified);

                createdAdapterId = adapterId;
                ownershipUncertain = result.OutcomeUnknown;
                if (ownershipUncertain || !result.Response.Success)
                    return new(ApiResponse.Fail(result.Response.Success ? SR.Warn_Gpu_RollbackAdapterNotIdentified : result.Response.Error,
                        result.Response.Code, result.Response.ErrorSource, result.Response.Exception,
                        ownershipUncertain ? ApiErrorKind.OutcomeUnknown : ApiErrorKind.CleanupRequired),
                        createdAdapterId, ownershipUncertain);
                return new(ApiResponse.Ok(), createdAdapterId);
            }
            catch (Exception ex)
            {
                return new(ApiResponse.Fail(ex.Message, exception: ex, kind: ApiErrorKind.OutcomeUnknown),
                    createdAdapterId, OwnershipUncertain: true);
            }
        }

        /// <summary>移除所查询的 GPU 分配，执行前重新核对其属于目标虚拟机。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <param name="assignment">GetVmGpuAssignmentsAsync 返回的分配对象。</param>
        /// <returns>移除结果；对象归属不符、设备已移除或查询失败均明确报告。</returns>
        /// <editentry label="移除 GPU 分区" category="GPU"/>
        public Task<ApiResponse> RemoveGpuPartitionAsync(Guid vmId, VmGpuAssignment assignment)
        {
            ArgumentNullException.ThrowIfNull(assignment);
            return RemoveGpuPartitionAsync(vmId, assignment.AdapterId);
        }

        internal Task<ApiResponse> RemoveGpuPartitionAsync(Guid vmId, string adapterId) =>
            VmSettingsWriteLock.RunAsync(vmId, () => RemoveUnderLockAsync(vmId, adapterId));

        private async Task<ApiResponse> RemoveUnderLockAsync(Guid vmId, string adapterId)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId);
            HostResourceLock.AssertHeld(VmSettingsWriteLock.Resource(vmId));
            if (vmId == Guid.Empty) return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
            var vmState = await VmConfigurationState.ReadAsync(vmId).ConfigureAwait(false);
            if (!vmState.HasData)
                return vmState.Success
                    ? ApiResponse.Fail(SR.Error_Vm_NotFound(vmId), kind: ApiErrorKind.NotFound)
                    : ApiResponse.FromFailure(vmState);
            var condition = GetPartitionModificationCondition(vmState.Data.State);
            if (!condition.CanModify)
                return condition.ToResponse();
            var current = await TryGetVmGpuAdaptersAsync(vmId, allowDisplayFallback: false);
            if (!current.Success) return ApiResponse.Fail(SR.Gpu_AssignmentsReadFailed);
            var matches = current.Adapters.Where(a => string.Equals(a.Id, adapterId, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length > 1) return ApiResponse.Fail(SR.Gpu_AdapterIdentityNotUnique, kind: ApiErrorKind.AmbiguousTarget);
            var targetAdapter = matches.SingleOrDefault();
            if (string.IsNullOrEmpty(adapterId) || string.IsNullOrEmpty(targetAdapter.Id))
                return ApiResponse.Fail(SR.Gpu_AssignmentMissingOrWrongVm, kind: ApiErrorKind.Conflict);
            var adapter = await WmiApi.QueryFirstAsync(
                $"SELECT * FROM Msvm_GpuPartitionSettingData WHERE InstanceID = '{WmiApi.Escape(adapterId)}'",
                obj => obj.Path.Path);
            if (!adapter.HasData) return ApiResponse.Fail(adapter.Success ? SR.Gpu_AssignmentNotFound : adapter.Error,
                adapter.Code, adapter.ErrorSource, adapter.Exception, adapter.Success ? ApiErrorKind.NotFound : adapter.ErrorKind);
            var removeResult = await WmiApi.InvokeAsync("SELECT * FROM Msvm_VirtualSystemManagementService", "RemoveResourceSettings",
                p => p["ResourceSettings"] = new[] { adapter.Data! });
            if (!removeResult.Success) return removeResult;

            return await FinishRemovalAsync(adapterId, targetAdapter.InstancePath,
                () => TryGetVmGpuAdaptersAsync(vmId, allowDisplayFallback: false),
                key => VmMetadataService.RemoveGpuDriverVersionUnderLockAsync(vmId, key));
        }

        internal static async Task<ApiResponse> FinishRemovalAsync(string adapterId, string previousPath,
            Func<Task<(bool Success, List<(string Id, string InstancePath)> Adapters)>> readAfter,
            Func<string, Task<ApiResponse>> clearVersion)
        {
            var removed = OperationStepResult.From("RemoveGpuAdapter", ApiResponse.Ok());
            var after = await readAfter();
            if (!after.Success)
                return ApiResponse.Fail(SR.Gpu_PostRemovalGpuListVerifyFailed, kind: ApiErrorKind.OutcomeUnknown).WithSteps([removed]);
            if (after.Adapters.Any(a => string.Equals(a.Id, adapterId, StringComparison.OrdinalIgnoreCase)))
                return ApiResponse.Fail(SR.Gpu_AdapterStillExistsAfterRemoval, kind: ApiErrorKind.Conflict).WithSteps([removed]);
            string key = VmMetadataService.NormalizeGpuDriverKey(previousPath);
            if (key.Length == 0 || after.Adapters.Any(a => string.IsNullOrWhiteSpace(a.InstancePath)))
                return ApiResponse.Fail(SR.Gpu_RemainingGpuOwnershipUnconfirmed, kind: ApiErrorKind.CleanupRequired)
                    .WithSteps([removed]);
            if (after.Adapters.Any(a => VmMetadataService.NormalizeGpuDriverKey(a.InstancePath) == key))
                return ApiResponse.Ok().WithSteps([removed]);
            ApiResponse metadata;
            try { metadata = await clearVersion(key); }
            catch (Exception error)
            {
                var failure = ApiFailure.From(error);
                metadata = ApiResponse.Fail(failure.Message, failure.Code, failure.Source, error, failure.Kind);
            }
            var steps = new[] { removed, OperationStepResult.From("RemoveGpuDriverVersion", metadata) };
            return metadata.Success ? metadata.WithSteps(steps) : ApiResponse.Fail(metadata.Error, metadata.Code,
                metadata.ErrorSource, metadata.Exception, metadata.ErrorKind == ApiErrorKind.OutcomeUnknown ?
                    ApiErrorKind.OutcomeUnknown : ApiErrorKind.CleanupRequired).WithSteps(steps);
        }
        #endregion
    }
}
