using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExHyperV.Models;
using ExHyperV.Tools;
using Microsoft.Win32;

namespace ExHyperV.Services
{
    /// <summary>虚拟 GPU 分配及来宾驱动部署入口。单项方法提供底层能力；需要分步确认的完整流程使用 GpuDeploymentSession。</summary>
    public class VmGpuService
    {
        private readonly VmQueryService _queryService;
        private readonly AsyncLocal<ConcurrentQueue<string>?> _linkWarnings = new();
        private readonly AsyncLocal<GpuDriverPackagePlan?> _activeDriverPackagePlan = new();
        private readonly AsyncLocal<GpuDeploymentFileOperations?> _deploymentFiles = new();
        private readonly AsyncLocal<GuestVolumeFiles?> _guestVolume = new();

        /// <summary>建立 GPU 服务，复用传入的虚拟机查询服务。</summary>
        /// <param name="queryService">用于虚拟机身份和来宾网络等查询的服务。</param>
        public VmGpuService(VmQueryService queryService)
        {
            _queryService = queryService;
        }

        private class VmDiskTarget
        {
            public bool IsPhysical { get; set; }
            public string Path { get; set; } = string.Empty;        // 虚拟文件的VHDX 路径
            public int PhysicalDiskNumber { get; set; } // 物理硬盘的 Disk Number (e.g. 0, 1, 2)
        }


        private GpuRegistryApplyOutcome ApplyOptionalRegistryEnhancement(
            string hivePath,
            string mountKey,
            Action<Microsoft.Win32.RegistryKey> edit,
            Action<GpuRegistryApplyOutcome>? onStuckHive = null)
        {
            // 临时特权线程不继承 AsyncLocal，先固定本次部署的警告接收者。
            var volume = _guestVolume.Value ?? throw new InvalidOperationException("Missing guest volume.");
            string configDirectory = Path.GetDirectoryName(hivePath)
                ?? throw new GuestVolumeBoundaryException(SR.Gpu_OfflineRegistryPathInvalid(hivePath));
            using var parents = volume.PinDirectory(configDirectory);
            if (!File.Exists(hivePath))
            {
                string missingMsg = SR.Gpu_RegistryEnhancementFileMissingWarning(mountKey,hivePath,Path.GetFileName(hivePath));
                CoreDiagnostics.Report("RegistryEnhancementWarning", details: "stage=missing_hive");
                _linkWarnings.Value?.Enqueue(missingMsg);
                return new GpuRegistryApplyOutcome(GpuRegistryApplyStatus.SkippedOrPartialWarning, mountKey, hivePath);
            }

            using var hive = volume.PinFile(hivePath, allowWrites: true);
            var logs = new List<Microsoft.Win32.SafeHandles.SafeFileHandle>();
            try
            {
                foreach (string log in Directory.EnumerateFiles(configDirectory, Path.GetFileName(hivePath) + ".*"))
                    logs.Add(volume.PinFile(log, allowWrites: true));
                // 临时特权线程不继承 AsyncLocal，因此必须在进入前固定警告接收者与恢复日志引用。
                var warnings = _linkWarnings.Value;
                var recoveryJournal = GpuRecoveryJournal.Current;
                return GpuRegistryEnhancement.Apply(
                    hivePath,
                    mountKey,
                    edit,
                    warning => warnings?.Enqueue(warning),
                    onHiveStillMounted: stuck =>
                    {
                        onStuckHive?.Invoke(stuck);
                        GpuDiskRecovery.OfflineHive(stuck.MountKey, stuck.HivePath, recoveryJournal);
                    },
                    onDiagnostic: (stage, error) =>
                        CoreDiagnostics.Report("RegistryEnhancementWarning", error: error, details: $"stage={stage}"));
            }
            finally { foreach (var handle in logs) handle.Dispose(); }
        }


        // 挂载VHDX时寻找可用的盘符
        private char GetFreeDriveLetter()
        {
            var usedLetters = DriveInfo.GetDrives().Select(d => d.Name[0]).ToList();
            for (char c = 'Z'; c >= 'A'; c--)
            {
                if (!usedLetters.Contains(c))
                {
                    return c;
                }
            }
            throw new IOException(Properties.Resources.Error_NoAvailableDriveLetters);
        }

        #region 硬件信息与虚拟机查询
        /// <summary>按稳定身份读取虚拟机 GPU 分配；查询失败不伪装为空清单。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <returns>分配记录或查询错误，缺少宿主显示信息时仍保留设备身份。</returns>
        /// <remarks>旧宿主缺少 HostResource 时，会用第一张可分区 GPU 补充候选信息。精确关联使用 VmGpuFields 查询，并检查字段状态。</remarks>
        public async Task<ApiResponse<IReadOnlyList<VmGpuAssignment>>> GetVmGpuAssignmentsAsync(Guid vmId)
        {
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
                var guestDriverVersions = metaResult.HasData
                    ? VmMetadataService.ParseGpuDriversMap(metaResult.Data)
                    : null;
                return ApiResponse<IReadOnlyList<VmGpuAssignment>>.Ok(
                    BuildGpuAssignments(adapters.Adapters, hostGpus, guestDriverVersions).AsReadOnly());
            }
            catch (Exception ex) { return ApiResponse<IReadOnlyList<VmGpuAssignment>>.Fail(ex.Message, exception: ex); }
        }

        internal static List<VmGpuAssignment> BuildGpuAssignments(
            IReadOnlyList<(string Id, string InstancePath)> adapters,
            IReadOnlyList<HostGpuInfo> hostGpus,
            IReadOnlyDictionary<string, string>? guestDriverVersions = null)
        {
            var assignments = new List<VmGpuAssignment>();
            foreach (var adapter in adapters)
            {
                var matchedHostGpu = hostGpus.FirstOrDefault(h =>
                    !string.IsNullOrEmpty(h.InstanceId) &&
                    !string.IsNullOrEmpty(adapter.InstancePath) &&
                    (adapter.InstancePath.Contains(h.InstanceId, StringComparison.OrdinalIgnoreCase) ||
                     NormalizeAssignmentDeviceId(h.InstanceId) == NormalizeAssignmentDeviceId(adapter.InstancePath)));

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

        // Assignment matching keeps the original separator-insensitive UI rule;
        // partitionable-device discovery uses NormalizeDeviceId separately.
        private static string NormalizeAssignmentDeviceId(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return string.Empty;
            var normalizedId = deviceId.ToUpper();
            if (normalizedId.StartsWith(@"\\?\")) normalizedId = normalizedId.Substring(4);
            int suffixIndex = normalizedId.IndexOf("#{");
            if (suffixIndex != -1) normalizedId = normalizedId.Substring(0, suffixIndex);
            return normalizedId.Replace('\\', '#').Replace("#", "");
        }

        /// <summary>查询虚拟 GPU 适配器并保留成功标记，区分无设备和查询失败。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <param name="allowDisplayFallback">是否允许读取资源池首项作为显示候选。</param>
        /// <returns>Success 表示查询成功，Adapters 为 Id 与 InstancePath 列表，失败时为空。</returns>
        /// <remarks>旧版宿主缺少适配器资源路径时，使用资源池首项作为候选；多 GPU 环境需进一步核对物理设备。</remarks>
        internal async Task<(bool Success, List<(string Id, string InstancePath)> Adapters)> TryGetVmGpuAdaptersAsync(Guid vmId, bool allowDisplayFallback = true)
        {
            var result = new List<(string Id, string InstancePath)>();
            string scopePath = @"\\.\root\virtualization\v2";
            try
            {
                // Win10 早期 Msvm_GpuPartitionSettingData.HostResource 读不回 → 无法按分区对应物理 GPU。
                // 取主机首张(通常也是唯一)可分区 GPU 的 Name 兜底显示参数：单卡准确；多卡是引擎启动时自选、
                // 本就无法精确对应的固有局限(禁用其他卡强选的老思路已不在)。Win11 走 HostResource 精确路径、到不了这兜底。
                string firstPartitionableGpu = string.Empty;
                if (allowDisplayFallback)
                {
                    var pool = await WmiApi.QueryAsync("SELECT Name FROM Msvm_PartitionableGpu", obj => obj["Name"] as string);
                    if (!pool.Success) return (false, result);
                    firstPartitionableGpu = pool.Data?.FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? string.Empty;
                }

                string query = $"SELECT * FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(vmId)}";
                using var searcher = new ManagementObjectSearcher(scopePath, query);
                using var vmCollection = searcher.Get();
                using var computerSystem = vmCollection.Cast<ManagementObject>().FirstOrDefault();
                if (computerSystem == null) return (false, result);

                using var relatedSettings = computerSystem.GetRelated(
                    "Msvm_VirtualSystemSettingData",
                    "Msvm_SettingsDefineState",
                    null, null, null, null, false, null);
                using var virtualSystemSetting = relatedSettings.Cast<ManagementObject>().FirstOrDefault();
                if (virtualSystemSetting == null) return (false, result);

                using var gpuSettingsCollection = virtualSystemSetting.GetRelated(
                    "Msvm_GpuPartitionSettingData",
                    "Msvm_VirtualSystemSettingDataComponent",
                    null, null, null, null, false, null);

                foreach (var gpuSetting in gpuSettingsCollection.Cast<ManagementObject>())
                {
                    using var ownedSetting = gpuSetting;
                    string adapterId = gpuSetting["InstanceID"]?.ToString();
                    string instancePath = string.Empty;

                    string[]? hostResources = gpuSetting.HasProperty("HostResource") ? gpuSetting["HostResource"] as string[] : null;
                    if (hostResources != null && hostResources.Length == 1)
                    {
                        try
                        {
                            using var partitionableGpu = new ManagementObject(hostResources[0]);
                            partitionableGpu.Get();
                            instancePath = partitionableGpu["Name"]?.ToString();
                        }
                        catch (Exception diagnosticError) { CoreDiagnostics.Report("PartitionableGpuLookupFailed", error: diagnosticError); }
                    }

                    // HostResource 空/Unknown(Win10 早期) → 兜底用首张可分区 GPU 的 Name(单卡准确)
                    if (string.IsNullOrEmpty(instancePath) || instancePath.Contains("Unknown"))
                        instancePath = allowDisplayFallback ? firstPartitionableGpu : string.Empty;

                    if (string.IsNullOrEmpty(adapterId))
                    {
                        if (!allowDisplayFallback) return (false, []);
                    }
                    else result.Add((adapterId, instancePath));
                }
            }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("GpuWmiQueryFailed", error: ex);
                return (false, new List<(string Id, string InstancePath)>());
            }
            return (true, result);
        }

        internal async Task<Dictionary<string, Queue<string>>> TryQueryVmGpuPartitionChannelsAsync(Guid vmId)
        {
            var map = new Dictionary<string, Queue<string>>(StringComparer.OrdinalIgnoreCase);
            if (vmId == Guid.Empty)
                return map;

            string scopePath = @"\\.\root\virtualization\v2";
            try
            {
                var pool = await WmiApi.QueryAsync("SELECT Name FROM Msvm_PartitionableGpu", obj => obj["Name"] as string);
                string singleFallbackGpu = (pool.Success && pool.Data?.Count == 1)
                    ? (pool.Data[0] ?? string.Empty)
                    : string.Empty;

                string query = $"SELECT * FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(vmId)}";
                using var searcher = new ManagementObjectSearcher(scopePath, query);
                using var vmCollection = searcher.Get();
                using var computerSystem = vmCollection.Cast<ManagementObject>().FirstOrDefault();
                if (computerSystem == null)
                    return map;

                using var relatedSettings = computerSystem.GetRelated(
                    "Msvm_VirtualSystemSettingData",
                    "Msvm_SettingsDefineState",
                    null, null, null, null, false, null);
                using var virtualSystemSetting = relatedSettings.Cast<ManagementObject>().FirstOrDefault();
                if (virtualSystemSetting == null)
                    return map;

                using var gpuSettingsCollection = virtualSystemSetting.GetRelated(
                    "Msvm_GpuPartitionSettingData",
                    "Msvm_VirtualSystemSettingDataComponent",
                    null, null, null, null, false, null);

                foreach (var gpuSetting in gpuSettingsCollection.Cast<ManagementObject>())
                {
                    using var ownedSetting = gpuSetting;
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
                        instancePath = singleFallbackGpu;

                    string[]? vsIds = gpuSetting.HasProperty("VirtualSystemIdentifiers")
                        ? gpuSetting["VirtualSystemIdentifiers"] as string[]
                        : null;
                    if (string.IsNullOrWhiteSpace(instancePath) || vsIds is not { Length: > 0 })
                        continue;

                    string rawChannel = vsIds[0]?.Trim() ?? string.Empty;
                    if (!Guid.TryParse(rawChannel, out Guid parsedChannel))
                        continue;

                    string normKey = NormalizeAssignmentDeviceId(instancePath);
                    if (string.IsNullOrEmpty(normKey))
                        continue;

                    if (!map.TryGetValue(normKey, out Queue<string>? queue))
                    {
                        queue = new Queue<string>();
                        map[normKey] = queue;
                    }
                    queue.Enqueue(parsedChannel.ToString("D"));
                }
            }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("VmGpuChannelQueryFailed", error: ex);
            }

            return map;
        }
        #endregion

        #region 虚拟机状态与控制管理
        /// <summary>检查来宾缓存控制及高位 MMIO 是否满足当前 GPU 配置要求。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <returns>数据为 true 表示满足条件，false 表示需要配置；读取错误为失败响应。</returns>
        public async Task<ApiResponse<bool>> CheckVmForGpuAsync(Guid vmId)
        {
            try
            {
                // 读裸 WMI 的真实属性：HighMmioGapSize(MB) + GuestControlledCacheTypes。
                // 旧实现读 HighMemoryMappedIoSpace/HighMemoryMappedIoBaseAddress(字节)——那是 PowerShell Get-VM 对象的属性，
                // PowerShell 的 HighMemoryMappedIoSpace 属性不属于该 WMI 类，不能用于此处检测。
                var r = await WmiApi.QueryFirstAsync(
                    $"SELECT LowMmioGapSize, HighMmioGapSize, GuestControlledCacheTypes FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
                    obj => (
                        LowMmioMb: Convert.ToUInt64(obj["LowMmioGapSize"] ?? 0),
                        HighMmioMb: Convert.ToUInt64(obj["HighMmioGapSize"] ?? 0),
                        Cache: Convert.ToBoolean(obj["GuestControlledCacheTypes"] ?? false)));

                if (!r.HasData) return ApiResponse<bool>.Fail(r.Success ? SR.Gpu_VmConfigNotFound : r.Error, r.Code, r.ErrorSource, r.Exception, r.Success ? ApiErrorKind.NotFound : r.ErrorKind);

                // 与 ConfigureMmio 会写入的目标比对(同一 ComputeMmioPlan、主机自适应)，同时拦截旧版 3584+261120 超出 257 GiB 总上限的历史配置触发重配修复。
                ulong targetMb = VmMmioService.ComputeMmioPlan()?.HighSizeMiB ?? VmMmioService.DefaultHighSizeMiB;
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
            if (cancellationToken.IsCancellationRequested) return new([], [], [], true);
            if (vmId == Guid.Empty) return new([], [SR.Common_VmGuidRequired], []);
            var state = await VmConfigurationState.ReadAsync(vmId);
            if (!state.HasData || !state.Data!.IsPoweredOff)
                return new([], [state.Success ? SR.Gpu_VmMustBeOffForPartitionScan : state.Error], []);
            var storage = await VmStorageService.GetVmStorageItemsAsync(vmId);
            if (!storage.HasData) return new([], [storage.Error], []);
            var targets = storage.Data!.Where(i => i.DriveType == "HardDisk").Select(i => new VmDiskTarget
            {
                IsPhysical = i.DiskType == "Physical", Path = i.PathOrDiskNumber,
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
                    foreach (var partition in new DiskParser().GetPartitions($@"\\.\PhysicalDrive{number}"))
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
                                cleanup.Add(SR.Gpu_OperationUnconfirmedRecoverySkipped(label,error.Message));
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

        private static async Task<bool> IsMountedBitLockerVolumeUnlockedAsync(int diskNumber, int partitionNumber)
        {
            try
            {
                var accessResp = await WmiApi.QueryCimAsync(
                    $"SELECT AccessPaths FROM MSFT_Partition WHERE DiskNumber={diskNumber} AND PartitionNumber={partitionNumber}",
                    row => row["AccessPaths"] as string[] ?? [],
                    WmiScope.Storage);
                if (!accessResp.HasData || accessResp.Data.Count != 1)
                    return false;

                string? volumeGuidPath = accessResp.Data[0]
                    .FirstOrDefault(p => p.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrWhiteSpace(volumeGuidPath))
                    return false;
                if (!volumeGuidPath.EndsWith('\\'))
                    volumeGuidPath += '\\';

                var fsName = new System.Text.StringBuilder(64);
                if (!GetVolumeInformationW(volumeGuidPath, null, 0, out _, out _, out _, fsName, (uint)fsName.Capacity))
                    return false;

                return fsName.ToString().Equals("NTFS", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool GetVolumeInformationW(
            string lpRootPathName,
            System.Text.StringBuilder? lpVolumeNameBuffer,
            uint nVolumeNameSize,
            out uint lpVolumeSerialNumber,
            out uint lpMaximumComponentLength,
            out uint lpFileSystemFlags,
            System.Text.StringBuilder lpFileSystemNameBuffer,
            uint nFileSystemNameSize);

        private static async Task VerifyDiskTargetAsync(Guid vmId, VmDiskTarget target)
        {
            var state = await VmConfigurationState.ReadAsync(vmId);
            if (!state.HasData || !state.Data!.IsPoweredOff)
                throw new InvalidOperationException(SR.Gpu_VmNotOffDiskOperationStopped);
            var storage = await VmStorageService.GetVmStorageItemsAsync(vmId);
            if (!storage.HasData) throw new IOException(storage.Error);
            if (!storage.Data!.Any(item => item.DriveType == "HardDisk" &&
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
                            // 盘号锁可能排队；取得后重新核对映像仍对应这一块磁盘。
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
                    // 等锁取消或盘号发现失败，也必须处理本次挂载的清理责任。
                    // 收尾不沿用已取消的令牌；资源锁持续覆盖实际卸载。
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
        /// <summary>为虚拟机分配所选宿主 GPU 的分区；执行前重新解析当前可分区资源。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <param name="gpu">GetHostGpusAsync 返回的宿主 GPU，按其 PnP 设备身份重新查询。</param>
        /// <returns>添加和后续验证结果；验证失败时已创建的适配器可能保留。</returns>
        /// <remarks>创建结果或归属待确认时返回 OutcomeUnknown；确认失败且留有本次设备时返回 CleanupRequired。分步核对及清理使用 GpuDeploymentSession。</remarks>
    /// <editentry label="分配 GPU 分区" category="GPU"/>
        public async Task<ApiResponse> AssignGpuPartitionAsync(Guid vmId, HostGpuInfo gpu)
        {
            if (vmId == Guid.Empty) return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
            ArgumentNullException.ThrowIfNull(gpu);
            var hosts = await HostGpuService.GetHostGpusAsync();
            if (!hosts.HasData) return ApiResponse.Fail(hosts.Error, hosts.Code, hosts.ErrorSource, hosts.Exception, hosts.ErrorKind);
            var current = hosts.Data!.FirstOrDefault(item => string.Equals(item.InstanceId, gpu.InstanceId, StringComparison.OrdinalIgnoreCase));
            if (current is null || string.IsNullOrEmpty(current.PartitionableGpuPath))
                return ApiResponse.Fail(Properties.Resources.Error_Gpu_NoPartition, kind: ApiErrorKind.NotFound);
            return (await AssignGpuPartitionWithOwnershipAsync(vmId, current.PartitionableGpuPath)).Response;
        }

        /// <summary>为虚拟机新增绑定指定宿主 GPU 的分区适配器，并进行后续查询验证。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <param name="gpuInstancePath">宿主可分区 GPU 资源路径，通常使用 HostGpuInfo.PartitionableGpuPath。</param>
        /// <returns>操作响应与底层确认的新适配器身份；无法确认创建结果时保留不确定状态，禁止通过清单差异推断身份。</returns>
        /// <remarks>失败后可能保留新增设备；需要跟踪和清理时使用部署会话。</remarks>
        /// <param name="trace">记录本次原生创建调用的结果和资源身份；null 时由内部流程收集。</param>
        internal async Task<GpuAssignmentAttempt> AssignGpuPartitionWithOwnershipAsync(Guid vmId, string gpuInstancePath, WmiCreationTrace? trace = null)
        {
            try
            {
                return await HostResourceLock.RunAsync(VmSettingsWriteLock.Resource(vmId),
                    () => AssignUnderLockAsync(vmId, gpuInstancePath, trace));
            }
            catch (Exception error)
            {
                var failure = ApiFailure.From(error);
                return new(ApiResponse.Fail(failure.Message, failure.Code, failure.Source, error, failure.Kind));
            }
        }

        private async Task<GpuAssignmentAttempt> AssignUnderLockAsync(Guid vmId, string gpuInstancePath, WmiCreationTrace? trace)
        {
            bool ownershipUncertain = false;
            string? createdAdapterId = null;
            try
            {
                // 查 Msvm_PartitionableGpu 拿 WMI 对象路径
                var gpuResp = await WmiApi.QueryAsync(
                    "SELECT * FROM Msvm_PartitionableGpu",
                    obj => new { WmiPath = obj.Path.Path, Name = obj["Name"]?.ToString() ?? "" });
                if (!gpuResp.HasData) return new(ApiResponse.Fail(Properties.Resources.Error_Gpu_NoPartition));
                var matched = gpuResp.Data.FirstOrDefault(g =>
                    string.Equals(g.Name, gpuInstancePath, StringComparison.OrdinalIgnoreCase));
                if (matched == null) return new(ApiResponse.Fail(Properties.Resources.Error_Gpu_NoPartition));
                string gpuWmiPath = matched.WmiPath;

                // 查 ResourcePool → AllocationCapabilities → Default 模板
                var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
                using var poolSearcher = new ManagementObjectSearcher(ms,
                    new ObjectQuery("SELECT * FROM Msvm_ResourcePool WHERE ResourceType = 32770 AND ResourceSubType = 'Microsoft:Hyper-V:GPU Partition' AND Primordial = TRUE"));
                using var poolCollection = poolSearcher.Get();
                using var pool = poolCollection.Cast<ManagementObject>().FirstOrDefault();
                if (pool == null) return new(ApiResponse.Fail(Properties.Resources.Error_Gpu_NoPartition));

                using var capsCollection = pool.GetRelated("Msvm_AllocationCapabilities");
                using var caps = capsCollection.Cast<ManagementObject>().FirstOrDefault();
                if (caps == null) return new(ApiResponse.Fail(Properties.Resources.Error_Gpu_NoPartition));

                using var templateCollection = caps.GetRelated("Msvm_GpuPartitionSettingData");
                using var template = templateCollection.Cast<ManagementObject>()
                    .FirstOrDefault(t => t["InstanceID"]?.ToString()?.EndsWith("\\Default", StringComparison.OrdinalIgnoreCase) == true);
                if (template == null) return new(ApiResponse.Fail(Properties.Resources.Error_Gpu_NoPartition));

                // 设置 HostResource 为 WMI 路径，清空 InstanceID
                template["InstanceID"] = null;
                template["HostResource"] = new string[] { gpuWmiPath };
                string gpuXml = template.GetText(TextFormat.CimDtd20);

                // 查 VM SettingData 路径
                var vmSettingResp = await WmiApi.QueryFirstAsync(
                    $"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
                    obj => obj.Path.Path);
                if (!vmSettingResp.HasData) return new(ApiResponse.Fail(Properties.Resources.Error_Vm_GetSettings));

                // 只接收本次创建操作的回执，不通过设备清单的前后差异推断归属。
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
                    kind: ownershipUncertain ? ApiErrorKind.OutcomeUnknown : createdAdapterId != null ? ApiErrorKind.CleanupRequired : ApiErrorKind.OperationFailed),
                    createdAdapterId, ownershipUncertain);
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
                    return new(ApiResponse.Fail(result.Response.Success ? Properties.Resources.Warn_Gpu_RollbackAdapterNotIdentified : result.Response.Error,
                        result.Response.Code, result.Response.ErrorSource, result.Response.Exception, ApiErrorKind.OutcomeUnknown),
                        OwnershipUncertain: true);

                var path = new ManagementPath(paths[0]);
                if (!string.Equals(path.ClassName, "Msvm_GpuPartitionSettingData", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(Properties.Resources.Warn_Gpu_RollbackAdapterNotIdentified);
                using var created = new ManagementObject(ms, path, null);
                created.Get();
                string adapterId = created["InstanceID"]?.ToString() ?? "";
                var currentAdapters = await TryGetVmGpuAdaptersAsync(vmId);
                if (!currentAdapters.Success || string.IsNullOrWhiteSpace(adapterId)
                    || !currentAdapters.Adapters.Any(adapter => string.Equals(adapter.Id, adapterId, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(Properties.Resources.Warn_Gpu_RollbackAdapterNotIdentified);

                createdAdapterId = adapterId;
                ownershipUncertain = result.OutcomeUnknown;
                if (ownershipUncertain || !result.Response.Success)
                    return new(ApiResponse.Fail(result.Response.Success ? Properties.Resources.Warn_Gpu_RollbackAdapterNotIdentified : result.Response.Error,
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
            HostResourceLock.AssertHeld(VmSettingsWriteLock.Resource(vmId));
            if (vmId == Guid.Empty) return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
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

        #region Windows 驱动环境注入
        /// <summary>检查并校验本地 Linux GPU-PV 部署包压缩文件（.zip）。</summary>
        /// <param name="bundlePath">本地 .zip 部署包文件路径。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>包含版本、架构、预编译内核数量和文件大小的校验结果。</returns>
        public static async Task<ApiResponse<LinuxGpuPvBundleInfo>> InspectLinuxGpuPvBundleAsync(
            string bundlePath,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var info = await LinuxGpuPvBundleService.InspectAsync(bundlePath, null, null, cancellationToken).ConfigureAwait(false);
                return ApiResponse<LinuxGpuPvBundleInfo>.Ok(info);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return ApiResponse<LinuxGpuPvBundleInfo>.Fail(ex.Message, exception: ex,
                    kind: ex is LinuxBundleException or FileNotFoundException ? ApiErrorKind.InvalidArgument : ApiErrorKind.OperationFailed);
            }
        }

        /// <summary>向指定离线 Windows 系统分区同步宿主 GPU 驱动包及相关文件。</summary>
        /// <param name="vmId">已关闭的目标虚拟机的稳定 GUID。</param>
        /// <param name="gpuInstancePath">宿主 GPU 设备实例或分区资源路径。</param>
        /// <param name="gpuManu">GPU 芯片商名称，用于厂商相关文件处理。</param>
        /// <param name="selectedPartition">同一虚拟机由 ScanVmPartitionsAsync 产生的分区；磁盘来源不得改写。执行前重新核对挂接关系与物理盘身份。</param>
        /// <param name="progressCallback">可选的进展文本回调，应快速返回且不抛出异常；界面更新需调度到界面线程。</param>
        /// <returns>主要驱动同步是否成功及消息；可选文件和注册表增强问题通过 progressCallback 报告警告，不单独使主流程失败。</returns>
        /// <remarks>会临时挂载 VHD 或断开物理盘直通、联机并分配盘符。同磁盘或映像的 Core 操作跨进程排队，锁覆盖使用、卸载及重接；重接后再次恢复原宿主磁盘状态，覆盖期间的外部状态修改，身份不符时停止恢复。注册表增强的加载、写入或卸载失败仅告警，继续部署及原磁盘恢复流程；调用方需提供 progressCallback 接收这些警告。磁盘清理或重接失败返回 CleanupRequired，并保留业务错误；不回滚已复制驱动文件。</remarks>
        /// <editentry label="部署 Windows GPU 驱动" category="GPU"/>
        public Task<ApiResponse> SyncWindowsDriversAsync(
            Guid vmId,
            string gpuInstancePath,
            string gpuManu,
            DiskPartitionInfo selectedPartition,
            Action<string> progressCallback = null)
        {
            var gpus = new[]
            {
                new HostGpuInfo
                {
                    InstanceId = gpuInstancePath ?? string.Empty,
                    PartitionableGpuPath = gpuInstancePath ?? string.Empty,
                    Manu = gpuManu ?? string.Empty
                }
            };
            return SyncWindowsDriversCoreAsync(vmId, gpus, selectedPartition, progressCallback);
        }

        internal async Task<ApiResponse> SyncWindowsDriversCoreAsync(
            Guid vmId,
            IReadOnlyList<HostGpuInfo> gpus,
            DiskPartitionInfo selectedPartition,
            Action<string>? progressCallback = null)
        {
            if (vmId == Guid.Empty) return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
            if (gpus == null || gpus.Count == 0) return ApiResponse.Fail(SR.Gpu_HostGpuSelectionRequired, kind: ApiErrorKind.InvalidArgument);
            if (selectedPartition == null) return ApiResponse.Fail(Properties.Resources.Error_Common_NoPartitionSelected, kind: ApiErrorKind.InvalidArgument);
            if (selectedPartition.ScannedVmId != vmId || selectedPartition.ScannedDiskPath != selectedPartition.DiskPath ||
                selectedPartition.ScannedPhysical != selectedPartition.IsPhysicalDisk)
                return ApiResponse.Fail(SR.Gpu_PartitionNotFromOriginalScan, kind: ApiErrorKind.Conflict);
            var state = await VmConfigurationState.ReadAsync(vmId);
            if (!state.HasData || !state.Data!.IsPoweredOff) return ApiResponse.Fail(SR.Gpu_VmMustBeOff, kind: ApiErrorKind.InvalidState);
            var storage = await VmStorageService.GetVmStorageItemsAsync(vmId);
            if (!storage.HasData) return ApiResponse.Fail(storage.Error, storage.Code, storage.ErrorSource, storage.Exception, storage.ErrorKind);
            if (!storage.Data!.Any(item => item.DriveType == "HardDisk" &&
                (item.DiskType == "Physical") == selectedPartition.IsPhysicalDisk &&
                (selectedPartition.IsPhysicalDisk
                    ? int.TryParse(selectedPartition.DiskPath, out int diskNumber) && item.DiskNumber == diskNumber
                    : string.Equals(item.PathOrDiskNumber, selectedPartition.DiskPath, StringComparison.OrdinalIgnoreCase))))
                return ApiResponse.Fail(SR.Gpu_ScannedDiskNotOwnedByTargetVm, kind: ApiErrorKind.Conflict);

            var diskTarget = new VmDiskTarget
            {
                IsPhysical = selectedPartition.IsPhysicalDisk,
                Path = selectedPartition.IsPhysicalDisk ? null : selectedPartition.DiskPath,
                PhysicalDiskNumber = selectedPartition.IsPhysicalDisk ? int.Parse(selectedPartition.DiskPath) : 0
            };

            try
            {
                string result = await InjectWindowsDriversAsync(vmId, diskTarget, selectedPartition, gpus, progressCallback);
                return result == "OK" ? ApiResponse.Ok() : ApiResponse.Fail(result);
            }
            catch (OperationOutcomeUnknownException ex) { return ex.Result; }
            catch (Exception ex) { return ApiResponse.Fail(ex.Message, exception: ex, kind: ApiErrorKind.CleanupRequired); }
        }

        private async Task<string> InjectWindowsDriversAsync(
            Guid vmId, VmDiskTarget diskTarget, DiskPartitionInfo partition, IReadOnlyList<HostGpuInfo> gpus, Action<string>? progressCallback = null)
        {
            if (diskTarget.IsPhysical)
                return await HostDiskService.WithDiskLockAsync(diskTarget.PhysicalDiskNumber, async () =>
                {
                    await VerifyDiskTargetAsync(vmId, diskTarget);
                    return await InjectWindowsDriversCoreAsync(vmId, diskTarget, partition, gpus, -1, progressCallback);
                });
            var cleanup = new List<ApiResponse>();
            string result;
            try
            {
                result = await WithTemporaryImageAsync(vmId, diskTarget, false,
                    number => InjectWindowsDriversCoreAsync(vmId, diskTarget, partition, gpus, number, progressCallback),
                    cleanup.Add);
            }
            catch (Exception error)
            {
                if (error is OperationOutcomeUnknownException || cleanup.Any(item => item.ErrorKind == ApiErrorKind.OutcomeUnknown))
                    throw new OperationOutcomeUnknownException(ApiResponse.Fail(string.Join(Environment.NewLine,
                        new[] { error.Message }.Concat(cleanup.Select(item => item.Error))), exception: error, kind: ApiErrorKind.OutcomeUnknown));
                if (cleanup.Count > 0) throw new AggregateException(error, new IOException(string.Join(Environment.NewLine, cleanup.Select(item => item.Error))));
                throw;
            }
            if (cleanup.Any(item => item.ErrorKind == ApiErrorKind.OutcomeUnknown))
                throw new OperationOutcomeUnknownException(ApiResponse.Fail(string.Join(Environment.NewLine,
                    (result == "OK" ? Enumerable.Empty<string>() : new[] { result }).Concat(cleanup.Select(item => item.Error))), kind: ApiErrorKind.OutcomeUnknown));
            if (cleanup.Count > 0)
                throw new IOException(string.Join(Environment.NewLine,
                    (result == "OK" ? Enumerable.Empty<string>() : new[] { result }).Concat(cleanup.Select(item => item.Error))));
            return result;
        }

        private async Task<string> InjectWindowsDriversCoreAsync(
            Guid vmId, VmDiskTarget diskTarget, DiskPartitionInfo partition, IReadOnlyList<HostGpuInfo> gpus,
            int mountedDiskNumber, Action<string>? progressCallback)
        {
            string assignedDriveLetter = null;
            GpuRecoveryWork? letterRecovery = null;
            int hostDiskNumber = -1;
            string savedCtrlType = "SCSI";
            int savedCtrlNum = 0;
            int savedCtrlLoc = 0;
            string? savedControllerId = null;
            bool isPhysical = diskTarget.IsPhysical;
            bool detachSuccess = false;
            bool mutationUnknown = false;
            HostDiskSnapshot? originalPhysicalDisk = null;
            string? operationFailure = null;
            Exception? operationException = null;
            var stuckHives = new List<GpuRegistryApplyOutcome>();
            var linkWarnings = new ConcurrentQueue<string>();
            _linkWarnings.Value = linkWarnings;



            void Log(string msg) => progressCallback?.Invoke(msg);
            string Failure(string message) { operationFailure = message; return message; }

            try
            {
                if (isPhysical)
                {
                    Log(string.Format(Properties.Resources.Msg_Gpu_DismountingDisk, diskTarget.PhysicalDiskNumber));
                    hostDiskNumber = diskTarget.PhysicalDiskNumber;
                    var before = await HostDiskService.ReadDiskSnapshotAsync(hostDiskNumber);
                    if (!before.HasData || !before.Data!.SameDevice(before.Data))
                        return Failure(SR.Gpu_PhysicalDiskIdentityUnconfirmed);
                    originalPhysicalDisk = before.Data;
                    if (partition.ScannedDiskIdentity is not { } expected || !expected.SameDevice(originalPhysicalDisk))
                        return Failure(SR.Gpu_PhysicalDiskIdentityChangedRescan);
                    GpuDiskRecovery.DiskState(vmId, originalPhysicalDisk);
                    var detachResult = await VmStorageService.DetachPhysicalDiskUnderLockAsync(vmId, ToDiskInfo(originalPhysicalDisk),
                        (slot, controllerId) =>
                        {
                            savedControllerId = controllerId;
                            GpuDiskRecovery.Attachment(vmId, originalPhysicalDisk, slot, controllerId);
                        });
                    OperationOutcomeUnknownException.ThrowIfUnknown(detachResult);
                    if (!detachResult.Success) return Failure(Properties.Resources.Error_Gpu_DiskNotFound);
                    savedCtrlType = detachResult.Data!.ControllerType;
                    savedCtrlNum = detachResult.Data!.ControllerNumber;
                    savedCtrlLoc = detachResult.Data!.Location;
                    detachSuccess = true;



                    var online = await HostDiskService.SetDiskOfflineStatusCoreAsync(hostDiskNumber, false);
                    OperationOutcomeUnknownException.ThrowIfUnknown(online);
                    if (!online.Success) return Failure(online.Error);
                    var writable = await HostDiskService.SetDiskReadOnlyCoreAsync(hostDiskNumber, false);
                    OperationOutcomeUnknownException.ThrowIfUnknown(writable);
                    if (!writable.Success) return Failure(writable.Error);

                }
                else
                {
                    hostDiskNumber = mountedDiskNumber;
                }

                Log(string.Format(Properties.Resources.Msg_Gpu_AssignTempDrive, hostDiskNumber, partition.PartitionNumber));

                char suggestedLetter = GetFreeDriveLetter();
                letterRecovery = await GpuDiskRecovery.DriveLetterAsync(vmId, hostDiskNumber, partition.PartitionNumber, suggestedLetter,
                    isPhysical ? null : diskTarget.Path);
                var assignResult = await HostDiskService.AssignPartitionDriveLetterCoreAsync(hostDiskNumber, partition.PartitionNumber, suggestedLetter);
                OperationOutcomeUnknownException.ThrowIfUnknown(assignResult);
                if (!assignResult.Success)
                    return Failure(string.Format(
                        Properties.Resources.Error_Gpu_InjectFailed,
                        Properties.Resources.Error_Gpu_AssignDriveLetterFailed));
                assignedDriveLetter = $"{suggestedLetter}:\\";

                var volResp = await WmiApi.QueryFirstCimAsync(
                    $"SELECT * FROM MSFT_Volume WHERE DriveLetter = '{assignedDriveLetter[0]}'",
                    obj => obj["FileSystem"]?.ToString() ?? "",
                    WmiScope.Storage);

                if (volResp.HasData && string.IsNullOrWhiteSpace(volResp.Data))
                    return Failure(Properties.Resources.Error_Gpu_BitLocker);


                var partitionPaths = await WmiApi.QueryCimAsync(
                    $"SELECT AccessPaths FROM MSFT_Partition WHERE DiskNumber={hostDiskNumber} AND PartitionNumber={partition.PartitionNumber}",
                    row => row["AccessPaths"] as string[] ?? [], WmiScope.Storage);
                if (!partitionPaths.HasData || partitionPaths.Data.Count != 1)
                    throw new IOException(SR.Gpu_TargetPartitionVolumePathUnverified);
                string guestRoot = GuestVolumeFiles.PartitionVolume(partitionPaths.Data[0], suggestedLetter);
                using var volume = new GuestVolumeFiles(guestRoot);
                _guestVolume.Value = volume;
                _deploymentFiles.Value = new GpuDeploymentFileOperations(volume, linkWarnings.Enqueue);
                if (!Directory.Exists(Path.Combine(guestRoot, "Windows", "System32")))
                {
                    return Failure(string.Format(Properties.Resources.Error_Gpu_InvalidSystemPart, guestRoot));
                }

                Dictionary<string, Queue<string>> channelByGpu = await TryQueryVmGpuPartitionChannelsAsync(vmId);
                List<GpuDriverPackagePlan> packagePlans = await Task.Run(() =>
                    gpus.Select(gpu =>
                    {
                        string gpuPath = string.IsNullOrEmpty(gpu.PartitionableGpuPath) ? gpu.InstanceId : gpu.PartitionableGpuPath;
                        string normKey = NormalizeAssignmentDeviceId(gpuPath);
                        if (string.IsNullOrEmpty(normKey))
                            normKey = NormalizeAssignmentDeviceId(gpu.InstanceId);
                        string? channelGuid = null;
                        if (!string.IsNullOrEmpty(normKey) &&
                            channelByGpu.TryGetValue(normKey, out Queue<string>? channelQueue) &&
                            channelQueue.Count > 0)
                        {
                            channelGuid = channelQueue.Dequeue();
                        }
                        return GpuDriverPackageResolver.Resolve(gpuPath, gpu.Manu, channelGuid);
                    }).ToList());

                foreach (GpuDriverPackagePlan packagePlan in packagePlans)
                {
                    foreach (string warning in packagePlan.Warnings) Log(warning);
                }

                string hostFileRepository = packagePlans[0].HostFileRepository;
                string destFolder = Path.Combine(guestRoot, "Windows", "System32", "HostDriverStore", "FileRepository");

                // Inspect guest capabilities, capture host metadata, and validate/merge multi-GPU plans BEFORE modifying guest files.
                (GuestWindowsCapabilities guestCaps, GpuWindowsMergedPlan mergedPlan) = await Task.Run(() =>
                {
                    GuestWindowsCapabilities caps = GuestWindowsCapabilities.Inspect(volume);
                    List<GpuWindowsVendorPlan> vendorPlans = packagePlans
                        .Select(GpuWindowsVendorProfileRegistry.CaptureHostPlan)
                        .ToList();
                    GpuWindowsMergedPlan merged = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, vendorPlans);
                    return (caps, merged);
                });

                Log(Properties.Resources.Msg_Gpu_SyncingFiles);
                await CopyDriverRepositoryAsync(hostFileRepository, destFolder, packagePlans, mergedPlan, Log);

                await Task.Run(() =>
                {
                    foreach (GpuBoundFilePromotion bound in mergedPlan.FilePromotions)
                    {
                        _activeDriverPackagePlan.Value = bound.PackagePlan;
                        try
                        {
                            LinkSingleFile(
                                guestRoot,
                                bound.Rule.SourceName,
                                bound.Rule.TargetName,
                                bound.Rule.TargetSubDir,
                                bound.Rule.Mode,
                                bound.Rule.PreferredPackageNames,
                                bound.Rule.RequirePreferredPackage,
                                bound.Rule.AllowAbsentInPackage,
                                guestCaps,
                                bound.Rule.UsePhysicalCopy);
                        }
                        catch (Exception ex) when (!GuestVolumeBoundaryException.IsBoundaryFailure(ex))
                        {
                            Log($"[GPU Optional] File promotion was incomplete ({bound.Rule.TargetName}): {ex.Message}");
                        }
                    }

                    bool drsDirectoryPreparedInGuest = false;
                    if (mergedPlan.NvidiaDrsSpec != null && guestCaps.HasProgramData)
                    {
                        try
                        {
                            string guestDrsDir = Path.Combine(guestRoot, "ProgramData", "NVIDIA Corporation", "Drs");
                            using (volume.PinDirectory(guestDrsDir, create: true))
                            {
                                drsDirectoryPreparedInGuest = true;
                            }
                        }
                        catch (Exception ex) when (!GuestVolumeBoundaryException.IsBoundaryFailure(ex))
                        {
                            Log($"[GPU Optional] Unable to prepare NVIDIA DRS directory: {ex.Message}");
                        }
                    }

                    bool ngxFilesVerifiedInGuest = false;
                    if (mergedPlan.NvidiaNgxSpec != null)
                    {
                        string guestPkgDir = Path.Combine(destFolder, mergedPlan.NvidiaNgxSpec.PrimaryPackageName);
                        ngxFilesVerifiedInGuest = mergedPlan.NvidiaNgxSpec.VerifiedHostDllNames.All(rel =>
                        {
                            string guestDll = Path.Combine(guestPkgDir, rel);
                            if (!File.Exists(guestDll)) return false;
                            using (volume.PinFile(guestDll))
                            {
                                return true;
                            }
                        });

                        if (ngxFilesVerifiedInGuest && mergedPlan.NvidiaNgxSpec.OptionalBuiltinDllNamesOrEmpty.Count > 0)
                        {
                            int presentBuiltins = 0;
                            foreach (string rel in mergedPlan.NvidiaNgxSpec.OptionalBuiltinDllNamesOrEmpty)
                            {
                                string guestBuiltin = Path.Combine(guestPkgDir, rel);
                                if (!File.Exists(guestBuiltin)) continue;
                                try
                                {
                                    using (volume.PinFile(guestBuiltin))
                                    {
                                        presentBuiltins++;
                                    }
                                }
                                catch (Exception ex) when (!GuestVolumeBoundaryException.IsBoundaryFailure(ex))
                                {
                                    Log($"[GPU Optional] NGX optional snippet verification skipped ({rel}): {ex.Message}");
                                }
                            }
                            if (presentBuiltins > 0)
                            {
                                Log($"[GPU NGX] Verified {presentBuiltins}/{mergedPlan.NvidiaNgxSpec.OptionalBuiltinDllNamesOrEmpty.Count} optional driver-bundled NGX feature snippet(s).");
                            }
                        }

                        // NVIDIA NGX loaders (NGXGetPathUsingQAI inside both SDK & _nvngx.dll) query the host registry path
                        // via D3DKMT without path translation, yielding C:\Windows\System32\DriverStore\FileRepository\<pkg>.
                        // Mirror only the selected package folder as an NTFS junction into HostDriverStore without touching
                        // DriverStore\FileRepository ownership/ACL or real PnP packages.
                        if (ngxFilesVerifiedInGuest)
                        {
                            try
                            {
                                string guestDriverStoreRepo = Path.Combine(guestRoot, "Windows", "System32", "DriverStore", "FileRepository");
                                GuestDirectoryJunctionStatus juncStatus = volume.EnsureHostDriverStoreJunction(
                                    guestDriverStoreRepo,
                                    mergedPlan.NvidiaNgxSpec.PrimaryPackageName,
                                    useBackupRestorePrivilege: true);
                                Log($"[GPU NGX] DriverStore compatibility junction ({mergedPlan.NvidiaNgxSpec.PrimaryPackageName}): {juncStatus}.");
                            }
                            catch (Exception ex) when (!GuestVolumeBoundaryException.IsBoundaryFailure(ex))
                            {
                                Log($"[GPU Optional] DriverStore compatibility junction skipped ({mergedPlan.NvidiaNgxSpec.PrimaryPackageName}): {ex.Message}");
                            }
                        }
                    }

                    if (GpuWindowsPlanMergerAndExecutor.HasSystemCustomizations(mergedPlan))
                    {
                        Log(Properties.Resources.Msg_Gpu_InjectingReg);
                        string systemHiveFile = Path.Combine(guestRoot, "Windows", "System32", "Config", "SYSTEM");
                        string sysMountKey = $"ExHyperVOfflineSystem_{Guid.NewGuid():N}";
                        int updatedVgpuSlots = 0;
                        // 临时特权线程不继承 AsyncLocal，先捕获警告队列引用。
                        var systemWarnings = _linkWarnings.Value;
                        ApplyOptionalRegistryEnhancement(
                            systemHiveFile,
                            sysMountKey,
                            offlineSystem =>
                            {
                                updatedVgpuSlots = GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(
                                    offlineSystem,
                                    sysMountKey,
                                    mergedPlan,
                                    warn => systemWarnings?.Enqueue(warn));
                                IReadOnlyList<GpuVgpuDriverMetadataSpec> vgpuSpecs =
                                    mergedPlan.VgpuMetadataSpecs ?? Array.Empty<GpuVgpuDriverMetadataSpec>();
                                if (vgpuSpecs.Count > 0)
                                    ScheduleVgpuMetadataOnce(volume, offlineSystem, sysMountKey, vgpuSpecs, updatedVgpuSlots);
                            },
                            onStuckHive: stuckHives.Add);
                    }

                    if (GpuWindowsPlanMergerAndExecutor.HasSoftwareCustomizations(mergedPlan))
                    {
                        string softwareHiveFile = Path.Combine(guestRoot, "Windows", "System32", "Config", "SOFTWARE");
                        string softMountKey = $"ExHyperVOfflineSoftware_{Guid.NewGuid():N}";
                        ApplyOptionalRegistryEnhancement(
                            softwareHiveFile,
                            softMountKey,
                            offlineSoftware => GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(
                                offlineSoftware,
                                softMountKey,
                                mergedPlan,
                                ngxFilesVerifiedInGuest,
                                drsDirectoryPreparedInGuest),
                            onStuckHive: stuckHives.Add);
                    }
                });

                try
                {
                    var vendors = packagePlans
                        .Select(plan => plan.Vendor)
                        .Where(vendor => vendor != GpuDriverVendor.Unknown)
                        .Distinct();
                    await CopyVendorProgramFoldersAsync(vendors, guestRoot, guestCaps, Log);
                }
                catch (Exception ex) when (!GuestVolumeBoundaryException.IsBoundaryFailure(ex))
                {
                    Log($"[GPU Optional] Vendor software directories were not copied completely: {ex.Message}");
                }


                return "OK";
            }
            catch (OperationOutcomeUnknownException)
            {
                mutationUnknown = true;
                throw;
            }
            catch (Exception ex)
            {
                operationException = ex;
                CoreDiagnostics.Report("GuestDriverInjectionFailed", TraceEventType.Error, error: ex, vmId: vmId);
                return Failure(string.Format(Properties.Resources.Error_Gpu_InjectFailed, FormatDeploymentExceptionMessage(ex)));
            }
            finally
            {
                while (linkWarnings.TryDequeue(out string warning))
                {
                    try { Log(warning); }
                    catch (Exception diagnosticError) { CoreDiagnostics.Report("WarningObserverFailed", error: diagnosticError); }
                }
                _linkWarnings.Value = null;
                _activeDriverPackagePlan.Value = null;
                _deploymentFiles.Value = null;
                _guestVolume.Value = null;

                var cleanupErrors = new List<string>();
                bool hasStuckHive = stuckHives.Count > 0;
                foreach (GpuRegistryApplyOutcome stuck in stuckHives)
                {
                    cleanupErrors.Add(SR.Gpu_OfflineRegistryUnloadPendingDiskHeld(stuck.MountKey,stuck.UnloadError));
                }

                if (!mutationUnknown && !hasStuckHive && !string.IsNullOrEmpty(assignedDriveLetter))
                {
                    try
                    {
                        bool sameDisk;
                        if (isPhysical)
                        {
                            var current = await HostDiskService.ReadDiskSnapshotAsync(hostDiskNumber);
                            sameDisk = current.HasData && originalPhysicalDisk?.SameDevice(current.Data!) == true;
                        }
                        else
                        {
                            var image = await HostDiskService.ReadImageAsync(diskTarget.Path);
                            sameDisk = image.HasData && image.Data!.Attached && image.Data.Number == hostDiskNumber;
                        }
                        if (!sameDisk) cleanupErrors.Add(SR.Gpu_TemporaryDriveDiskUnconfirmed);
                        else
                        {
                            var removed = await HostDiskService.RemovePartitionAccessPathCoreAsync(hostDiskNumber,
                                partition.PartitionNumber, assignedDriveLetter[0]);
                            mutationUnknown |= removed.ErrorKind == ApiErrorKind.OutcomeUnknown;
                            if (!removed.Success) cleanupErrors.Add(SR.Gpu_TemporaryDriveLetterRemoveFailed + removed.Error);
                            else letterRecovery?.Finish();
                        }
                    }
                    catch (Exception ex) { cleanupErrors.Add(SR.Gpu_TemporaryDriveLetterRemoveFailed + ex.Message); }
                }

                if (!mutationUnknown && !hasStuckHive && isPhysical && hostDiskNumber != -1 && detachSuccess)
                {
                    try
                    {
                        // AddDrive 再次核对身份并自行处理直通所需的脱机状态。
                        var remountResult = await VmStorageService.AddDriveUnderLockAsync(vmId, new VmStorageAddRequest
                        {
                            ControllerType = savedCtrlType, ControllerNumber = savedCtrlNum, Location = savedCtrlLoc,
                            ExpectedControllerId = savedControllerId,
                            DriveType = "HardDisk", PathOrNumber = hostDiskNumber.ToString(), IsPhysical = true,
                            PhysicalDisk = ToDiskInfo(originalPhysicalDisk!)
                        });
                        mutationUnknown |= remountResult.ErrorKind == ApiErrorKind.OutcomeUnknown;
                        if (!remountResult.Success) cleanupErrors.Add(SR.Gpu_PhysicalDiskReattachFailed + remountResult.Error);
                    }
                    catch (Exception ex) { cleanupErrors.Add(SR.Gpu_PhysicalDiskReattachFailed + ex.Message); }
                    // 重新挂接也可能改变宿主属性，最终恢复必须位于它之后。
                    try
                    {
                        if (!mutationUnknown)
                        {
                            var restored = await HostDiskService.RestoreDiskCoreAsync(originalPhysicalDisk!);
                            mutationUnknown |= restored.ErrorKind == ApiErrorKind.OutcomeUnknown;
                            if (!restored.Success) cleanupErrors.Add(restored.Error);
                        }
                    }
                    catch (Exception ex) { cleanupErrors.Add(SR.Gpu_PhysicalDiskRestoreFailed + ex.Message); }
                }
                if (cleanupErrors.Count > 0)
                {
                    if (mutationUnknown)
                        throw new OperationOutcomeUnknownException(ApiResponse.Fail(string.Join(Environment.NewLine,
                            (operationFailure == null ? Enumerable.Empty<string>() : new[] { operationFailure }).Concat(cleanupErrors)),
                            exception: operationException, kind: ApiErrorKind.OutcomeUnknown));
                    if (hasStuckHive)
                    {
                        if (operationFailure != null) cleanupErrors.Insert(0, operationFailure);
                        throw new OfflineHiveStillMountedException(string.Join(Environment.NewLine, cleanupErrors), operationException);
                    }
                    var cleanupError = new IOException(string.Join(Environment.NewLine, cleanupErrors));
                    if (operationException != null) throw new AggregateException(operationException, cleanupError);
                    if (operationFailure != null) cleanupErrors.Insert(0, operationFailure);
                    throw new IOException(string.Join(Environment.NewLine, cleanupErrors));
                }
            }
        }

        private static HostDiskInfo ToDiskInfo(HostDiskSnapshot snapshot) => new()
        {
            Number = snapshot.Number, UniqueId = snapshot.UniqueId, SerialNumber = snapshot.SerialNumber,
            SizeBytes = snapshot.SizeBytes
        };

        private async Task CopyDriverRepositoryAsync(
            string hostFileRepository,
            string guestFileRepository,
            IReadOnlyList<GpuDriverPackagePlan> packagePlans,
            GpuWindowsMergedPlan mergedPlan,
            Action<string> log)
        {
            if (!Directory.Exists(hostFileRepository))
                throw new DirectoryNotFoundException($"Host DriverStore FileRepository was not found: {hostFileRepository}");

            log($"[GPU DriverStore] {hostFileRepository}");
            (GpuDriverClosureResult closure, int totalPackages) = await Task.Run(() =>
            {
                GpuDriverClosureResult resolvedClosure = GpuDriverClosureResolver.Resolve(hostFileRepository, packagePlans, mergedPlan);
                int count = resolvedClosure.IsMinimal
                    ? Directory.EnumerateDirectories(hostFileRepository).Count()
                    : 0;
                return (resolvedClosure, count);
            });
            foreach (string diagnostic in closure.Diagnostics)
                log($"[GPU DriverStore] {diagnostic}");

            if (!closure.IsMinimal)
            {
                log($"[GPU DriverStore] FullRepositoryFallback reason={closure.ReasonCode}: {closure.Reason}");
                await CopyDirectoryTreeAsync(hostFileRepository, guestFileRepository, readOnly: true);
                return;
            }

            log($"[GPU DriverStore] MinimalClosure packages={closure.SelectedPackageDirectories.Count}, skipped={Math.Max(0, totalPackages - closure.SelectedPackageDirectories.Count)}, total={totalPackages}");
            foreach (string packageName in closure.SelectedPackageDirectories)
            {
                string source = Path.Combine(hostFileRepository, packageName);
                string destination = Path.Combine(guestFileRepository, packageName);
                await CopyDirectoryTreeAsync(source, destination, readOnly: true);
            }
        }

        private Task CopyDirectoryTreeAsync(
            string sourceDirectory,
            string destinationDirectory,
            bool readOnly = false,
            Func<string, bool>? shouldSkipSubdirectory = null) =>
            Task.Run(() =>
            {
                string sourceRoot = Path.GetFullPath(sourceDirectory);
                string destinationRoot = Path.GetFullPath(destinationDirectory);
                var rootInfo = new DirectoryInfo(sourceRoot);
                if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    CoreDiagnostics.Report("SkippedReparseVendorSourceRoot", details: sourceRoot);
                    return;
                }
                var volume = _guestVolume.Value ?? throw new InvalidOperationException("Missing guest volume.");

                var pendingDirs = new Stack<(string Source, string Destination)>();
                pendingDirs.Push((sourceRoot, destinationRoot));
                var filesToCopy = new List<(string Source, string Destination)>();

                while (pendingDirs.Count > 0)
                {
                    var (currentSource, currentDestination) = pendingDirs.Pop();
                    using var directory = volume.PinDirectory(currentDestination, create: true);

                    foreach (FileInfo fileInfo in new DirectoryInfo(currentSource).EnumerateFiles())
                    {
                        if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                            continue;
                        string destFile = Path.Combine(currentDestination, fileInfo.Name);
                        filesToCopy.Add((fileInfo.FullName, destFile));
                    }

                    foreach (string subDir in Directory.EnumerateDirectories(currentSource))
                    {
                        var info = new DirectoryInfo(subDir);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                            continue;
                        string relSubDir = Path.GetRelativePath(sourceRoot, subDir);
                        if (shouldSkipSubdirectory?.Invoke(relSubDir) == true)
                            continue;
                        pendingDirs.Push((subDir, Path.Combine(currentDestination, info.Name)));
                    }
                }

                Parallel.ForEach(
                    filesToCopy,
                    new ParallelOptions { MaxDegreeOfParallelism = 32 },
                    pair => volume.CopyFile(pair.Source, pair.Destination, readOnly, preserveTimestamps: readOnly));
            });

        private static readonly object VgpuMetaOnceBinaryLock = new();
        private static byte[]? _vgpuMetaOnceServiceBinary;

        private static byte[] GetOrCompileVgpuMetaOnceServiceBinary()
        {
            byte[]? cached = Volatile.Read(ref _vgpuMetaOnceServiceBinary);
            if (cached != null)
                return cached;

            lock (VgpuMetaOnceBinaryLock)
            {
                if (_vgpuMetaOnceServiceBinary != null)
                    return _vgpuMetaOnceServiceBinary;

                // 仅在编译成功后缓存，避免瞬时或环境异常在进程生命周期内被永久锁死。
                byte[] compiled = CompileVgpuMetaOnceServiceBinary();
                Volatile.Write(ref _vgpuMetaOnceServiceBinary, compiled);
                return compiled;
            }
        }

        internal static void ScheduleVgpuMetadataOnce(
            GuestVolumeFiles volume,
            RegistryKey systemRoot,
            string mountKeyName,
            IReadOnlyList<GpuVgpuDriverMetadataSpec> metadata,
            int updatedSlots,
            Func<byte[]>? binaryProvider = null)
        {
            string activeControlSet = ResolveActiveOfflineControlSet(systemRoot, mountKeyName);
            string hostDriverStoreDir = Path.Combine(volume.Root, "Windows", "System32", "HostDriverStore");
            string exePath = Path.Combine(hostDriverStoreDir, ".exhyperv-vgpu-meta-once.exe");
            string dataPath = Path.Combine(hostDriverStoreDir, ".exhyperv-vgpu-meta-once.dat");
            string legacyScriptPath = Path.Combine(hostDriverStoreDir, ".exhyperv-vgpu-meta-once.ps1");
            string servicesRootPath = $@"{activeControlSet}\Services";
            string servicePath = $@"{servicesRootPath}\ExHyperVVgpuMetaOnce";

            if (metadata.Count == 0 || updatedSlots >= metadata.Count)
            {
                CleanupScheduledVgpuMetadataOnce(volume, systemRoot, mountKeyName, exePath, dataPath, legacyScriptPath);
                return;
            }

            try { volume.DeleteFileIfExists(legacyScriptPath); } catch { }

            // 先准备完整可执行负载与数据，再落盘并注册服务，任一步失败则清理残留孤儿文件。
            byte[] serviceBinary = (binaryProvider ?? GetOrCompileVgpuMetaOnceServiceBinary)();
            byte[] dataBytes = new System.Text.UTF8Encoding(false).GetBytes(SerializeVgpuMetadataDataLines(metadata));
            try
            {
                volume.WriteAllBytes(exePath, serviceBinary, readOnly: false);
                volume.WriteAllBytes(dataPath, dataBytes, readOnly: false);

                using RegistryKey service = SafeOfflineRegistry.CreateVerifiedSubKey(systemRoot, mountKeyName, servicePath);
                service.SetValue("Type", 0x10, RegistryValueKind.DWord);
                service.SetValue("Start", 2, RegistryValueKind.DWord);
                service.SetValue("ErrorControl", 0, RegistryValueKind.DWord);
                service.SetValue("ObjectName", "LocalSystem", RegistryValueKind.String);
                service.SetValue(
                    "ImagePath",
                    "\"%SystemRoot%\\System32\\HostDriverStore\\.exhyperv-vgpu-meta-once.exe\"",
                    RegistryValueKind.ExpandString);
            }
            catch
            {
                CleanupScheduledVgpuMetadataOnce(volume, systemRoot, mountKeyName, exePath, dataPath, legacyScriptPath);
                throw;
            }
        }

        private static void CleanupScheduledVgpuMetadataOnce(
            GuestVolumeFiles volume,
            RegistryKey systemRoot,
            string mountKeyName,
            string exePath,
            string dataPath,
            string legacyScriptPath)
        {
            foreach (string sub in systemRoot.GetSubKeyNames().Where(n => n.StartsWith("ControlSet", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    using RegistryKey? csServices = SafeOfflineRegistry.OpenVerifiedSubKey(systemRoot, mountKeyName, $@"{sub}\Services", writable: true);
                    csServices?.DeleteSubKeyTree("ExHyperVVgpuMetaOnce", throwOnMissingSubKey: false);
                }
                catch { }
            }
            try { volume.DeleteFileIfExists(exePath); } catch { }
            try { volume.DeleteFileIfExists(dataPath); } catch { }
            try { volume.DeleteFileIfExists(legacyScriptPath); } catch { }
        }

        private static string SerializeVgpuMetadataDataLines(IReadOnlyList<GpuVgpuDriverMetadataSpec> metadata)
        {
            var sb = new System.Text.StringBuilder();
            foreach (GpuVgpuDriverMetadataSpec item in metadata)
            {
                string channelGuid = SanitizeSingleLineField(item.PartitionChannelGuid);
                string driverDate = SanitizeSingleLineField(item.DriverDate);
                string driverDateDataB64 = Convert.ToBase64String(item.DriverDateData);
                string driverVersion = SanitizeSingleLineField(item.DriverVersion);
                sb.Append(channelGuid).Append('\t')
                  .Append(driverDate).Append('\t')
                  .Append(driverDateDataB64).Append('\t')
                  .Append(driverVersion).Append("\r\n");
            }
            return sb.ToString();
        }

        private static string SanitizeSingleLineField(string? value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;
            return value.Replace('\t', ' ').Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();
        }

        internal static byte[] CompileVgpuMetaOnceServiceBinary()
        {
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string[] candidates =
            {
                Path.Combine(winDir, @"Microsoft.NET\Framework64\v4.0.30319\csc.exe"),
                Path.Combine(winDir, @"Microsoft.NET\FrameworkArm64\v4.0.30319\csc.exe"),
                Path.Combine(winDir, @"Microsoft.NET\Framework\v4.0.30319\csc.exe")
            };
            string? cscPath = candidates.FirstOrDefault(File.Exists);
            if (cscPath == null)
                throw new FileNotFoundException("Inbox .NET Framework csc.exe was not found under Windows\\Microsoft.NET.");

            // 显式锁定 .NET Framework 参考程序集完整路径并隔离工作目录，
            // 防止自包含 .NET 宿主目录中的 System.dll / System.ServiceProcess.dll 转发桩劫持 csc.exe（CS1070）。
            string fxDir = Path.GetDirectoryName(cscPath)!;
            string mscorlibRef = Path.Combine(fxDir, "mscorlib.dll");
            string systemRef = Path.Combine(fxDir, "System.dll");
            string serviceProcessRef = Path.Combine(fxDir, "System.ServiceProcess.dll");
            foreach (string requiredRef in new[] { mscorlibRef, systemRef, serviceProcessRef })
            {
                if (!File.Exists(requiredRef))
                    throw new FileNotFoundException($"Inbox .NET Framework reference assembly was not found: {Path.GetFileName(requiredRef)}", requiredRef);
            }

            string tempDir = Path.Combine(Path.GetTempPath(), $"exhv-vgpu-once-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string srcFile = Path.Combine(tempDir, "VgpuMetaOnceService.cs");
                string outExe = Path.Combine(tempDir, ".exhyperv-vgpu-meta-once.exe");
                File.WriteAllText(srcFile, VgpuMetaOnceServiceSource, new System.Text.UTF8Encoding(false));

                var psi = new ProcessStartInfo
                {
                    FileName = cscPath,
                    WorkingDirectory = tempDir,
                    Arguments = $"/nologo /noconfig /nostdlib+ /optimize+ /target:exe /platform:anycpu /r:\"{mscorlibRef}\" /r:\"{systemRef}\" /r:\"{serviceProcessRef}\" /out:\"{outExe}\" \"{srcFile}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using Process proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start csc.exe.");
                Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = stderrTask.GetAwaiter().GetResult();
                proc.WaitForExit();
                if (proc.ExitCode != 0 || !File.Exists(outExe))
                    throw new InvalidOperationException($"Failed to compile ExHyperVVgpuMetaOnce service (exit={proc.ExitCode}): {stdout} {stderr}".Trim());

                return ReadFileBytesWithRetry(outExe);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static byte[] ReadFileBytesWithRetry(string path)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    var bytes = new byte[stream.Length];
                    stream.ReadExactly(bytes);
                    return bytes;
                }
                catch (Exception ex) when (attempt < 5 && (ex is IOException or UnauthorizedAccessException))
                {
                    Thread.Sleep(50 * (attempt + 1));
                }
            }
        }

        private const string VgpuMetaOnceServiceSource = @"
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using Microsoft.Win32;

internal sealed class SpecEntry
{
    public Guid ChannelGuid;
    public uint ExpectedSerial;
    public string DriverDate;
    public byte[] DateBytes;
    public string DriverVersion;
}

internal sealed class ResolvedTarget
{
    public SpecEntry Spec;
    public string DriverRelPath;
    public string PropertiesBaseKey;
}

internal sealed class ExHyperVVgpuMetaOnceService : ServiceBase
{
    private static readonly IntPtr HKEY_LOCAL_MACHINE = new IntPtr(unchecked((int)0x80000002));
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020u;
    private const uint TOKEN_QUERY = 0x0008u;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002u;
    private const uint REG_OPTION_BACKUP_RESTORE = 0x00000004u;
    private const uint KEY_READ_64 = 0x20119u;
    private const uint KEY_WRITE_64 = 0x2011Fu;
    private const uint DEVPROP_TYPE_FILETIME = 0xFFFF0010u;
    private const uint DEVPROP_TYPE_STRING = 0xFFFF0012u;
    private const uint SC_MANAGER_CONNECT = 0x0001u;
    private const uint SERVICE_DELETE_ACCESS = 0x00010000u;
    private const uint MOVEFILE_DELAY_UNTIL_REBOOT = 0x00000004u;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct LUID_AND_ATTRIBUTES { public long Luid; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TOKEN_PRIVILEGES { public uint PrivilegeCount; public LUID_AND_ATTRIBUTES Privilege; }

    [DllImport(""kernel32.dll"", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport(""kernel32.dll"", ExactSpelling = true)]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport(""kernel32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool MoveFileExW(string existingFileName, string newFileName, uint flags);

    [DllImport(""advapi32.dll"", ExactSpelling = true, SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr proc, uint access, out IntPtr token);

    [DllImport(""advapi32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string sys, string name, out long luid);

    [DllImport(""advapi32.dll"", ExactSpelling = true, SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr tok, bool disableAll, ref TOKEN_PRIVILEGES newState, uint len, IntPtr prev, IntPtr retLen);

    [DllImport(""advapi32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegOpenKeyExW(IntPtr hKey, string subKey, uint opts, uint sam, out IntPtr result);

    [DllImport(""advapi32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegCreateKeyExW(IntPtr hKey, string subKey, int res, string cls, uint opts, uint sam, IntPtr sa, out IntPtr result, out uint disp);

    [DllImport(""advapi32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueExW(IntPtr hKey, string name, int res, out uint type, IntPtr data, ref uint cb);

    [DllImport(""advapi32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegSetValueExW(IntPtr hKey, string name, int res, uint type, byte[] data, uint cb);

    [DllImport(""advapi32.dll"", ExactSpelling = true)]
    private static extern int RegCloseKey(IntPtr hKey);

    [DllImport(""advapi32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string machineName, string databaseName, uint desiredAccess);

    [DllImport(""advapi32.dll"", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string serviceName, uint desiredAccess);

    [DllImport(""advapi32.dll"", ExactSpelling = true, SetLastError = true)]
    private static extern bool DeleteService(IntPtr hService);

    [DllImport(""advapi32.dll"", ExactSpelling = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    private readonly ManualResetEvent _stopEvent = new ManualResetEvent(false);
    private volatile bool _stopping;

    public ExHyperVVgpuMetaOnceService()
    {
        ServiceName = ""ExHyperVVgpuMetaOnce"";
        CanStop = true;
        CanShutdown = true;
        AutoLog = false;
    }

    public static void Main()
    {
        ServiceBase.Run(new ExHyperVVgpuMetaOnceService());
    }

    protected override void OnStart(string[] args)
    {
        Thread worker = new Thread(RunWorker);
        worker.IsBackground = false;
        worker.Start();
    }

    protected override void OnStop()
    {
        _stopping = true;
        _stopEvent.Set();
    }

    protected override void OnShutdown()
    {
        _stopping = true;
        _stopEvent.Set();
    }

    private void RunWorker()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string dataPath = Path.Combine(baseDir, "".exhyperv-vgpu-meta-once.dat"");
        string exePath = Path.Combine(baseDir, "".exhyperv-vgpu-meta-once.exe"");
        try
        {
            EnablePrivileges();
            List<SpecEntry> specs = ReadSpecs(dataPath);
            if (specs.Count > 0)
            {
                DateTime deadline = DateTime.UtcNow.AddSeconds(120);
                List<ResolvedTarget> resolved = new List<ResolvedTarget>();
                while (DateTime.UtcNow < deadline)
                {
                    resolved.Clear();
                    bool allReady = true;
                    for (int i = 0; i < specs.Count; i++)
                    {
                        ResolvedTarget r = TryResolveTarget(specs[i]);
                        if (r == null) allReady = false;
                        else resolved.Add(r);
                    }
                    if (allReady && resolved.Count == specs.Count)
                        break;
                    if (_stopEvent.WaitOne(250))
                        break;
                }

                if (resolved.Count > 0)
                {
                    ApplyResolvedTargets(resolved);
                    if (!_stopEvent.WaitOne(300))
                        ApplyResolvedTargets(resolved);
                }
            }
        }
        catch { }
        finally
        {
            CleanupSelf(dataPath, exePath);
            if (!_stopping)
            {
                try { Stop(); } catch { }
            }
        }
    }

    private static List<SpecEntry> ReadSpecs(string dataPath)
    {
        List<SpecEntry> list = new List<SpecEntry>();
        if (!File.Exists(dataPath)) return list;
        string[] lines = File.ReadAllLines(dataPath, Encoding.UTF8);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) continue;
            string[] parts = line.Split('\t');
            if (parts.Length < 4) continue;
            Guid guid;
            if (!Guid.TryParse(parts[0].Trim(), out guid)) continue;
            byte[] dateBytes;
            try { dateBytes = Convert.FromBase64String(parts[2].Trim()); }
            catch { continue; }
            if (dateBytes == null || dateBytes.Length != 8) continue;
            string drvDate = parts[1].Trim();
            string drvVer = parts[3].Trim();
            if (drvDate.Length == 0 || drvVer.Length == 0) continue;
            SpecEntry entry = new SpecEntry();
            entry.ChannelGuid = guid;
            entry.ExpectedSerial = BitConverter.ToUInt32(guid.ToByteArray(), 0);
            entry.DriverDate = drvDate;
            entry.DateBytes = dateBytes;
            entry.DriverVersion = drvVer;
            list.Add(entry);
        }
        return list;
    }

    private static ResolvedTarget TryResolveTarget(SpecEntry spec)
    {
        using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        {
            using (RegistryKey vmbusRoot = hklm.OpenSubKey(@""SYSTEM\CurrentControlSet\Enum\VMBUS\{44c4f61d-4444-4400-9d52-802e27ede19f}"", false))
            {
                if (vmbusRoot == null) return null;
                string braced = spec.ChannelGuid.ToString(""B"");
                string bare = spec.ChannelGuid.ToString(""D"");
                string matchedVmbusChild = null;
                string[] vNames = vmbusRoot.GetSubKeyNames();
                for (int i = 0; i < vNames.Length; i++)
                {
                    string n = vNames[i];
                    if (n.Equals(braced, StringComparison.OrdinalIgnoreCase) ||
                        n.Equals(bare, StringComparison.OrdinalIgnoreCase) ||
                        n.EndsWith(""&"" + braced, StringComparison.OrdinalIgnoreCase) ||
                        n.EndsWith(""&"" + bare, StringComparison.OrdinalIgnoreCase))
                    {
                        if (matchedVmbusChild != null) return null;
                        matchedVmbusChild = n;
                    }
                }
                if (matchedVmbusChild == null) return null;

                string prefix;
                using (RegistryKey vNode = vmbusRoot.OpenSubKey(matchedVmbusChild, false))
                {
                    if (vNode == null) return null;
                    prefix = vNode.GetValue(""ParentIdPrefix"") as string;
                }
                if (string.IsNullOrWhiteSpace(prefix)) return null;
                prefix = prefix.Trim();

                using (RegistryKey pciRoot = hklm.OpenSubKey(@""SYSTEM\CurrentControlSet\Enum\PCI"", false))
                {
                    if (pciRoot == null) return null;
                    string matchedDev = null;
                    string matchedInst = null;
                    string matchedDrv = null;
                    string[] devNames = pciRoot.GetSubKeyNames();
                    for (int d = 0; d < devNames.Length; d++)
                    {
                        string devName = devNames[d];
                        if (!devName.StartsWith(""VEN_1414&DEV_008E"", StringComparison.OrdinalIgnoreCase))
                            continue;
                        using (RegistryKey devKey = pciRoot.OpenSubKey(devName, false))
                        {
                            if (devKey == null) continue;
                            string[] instNames = devKey.GetSubKeyNames();
                            for (int k = 0; k < instNames.Length; k++)
                            {
                                string instName = instNames[k];
                                if (!instName.Equals(prefix + ""&0"", StringComparison.OrdinalIgnoreCase) &&
                                    !instName.StartsWith(prefix + ""&"", StringComparison.OrdinalIgnoreCase))
                                    continue;

                                using (RegistryKey instKey = devKey.OpenSubKey(instName, false))
                                {
                                    if (instKey == null) continue;
                                    string loc = instKey.GetValue(""LocationInformation"") as string;
                                    uint serial;
                                    if (TryParseVpciSerial(loc, out serial) && serial != spec.ExpectedSerial)
                                        continue;
                                    if (matchedInst != null) return null;
                                    matchedDev = devName;
                                    matchedInst = instName;
                                    matchedDrv = instKey.GetValue(""Driver"") as string;
                                }
                            }
                        }
                    }

                    if (matchedDev == null || matchedInst == null || string.IsNullOrWhiteSpace(matchedDrv))
                        return null;
                    matchedDrv = matchedDrv.Trim();
                    if (!IsValidDisplayDriverRelPath(matchedDrv))
                        return null;

                    using (RegistryKey clsKey = hklm.OpenSubKey(@""SYSTEM\CurrentControlSet\Control\Class\"" + matchedDrv, false))
                    {
                        if (clsKey == null) return null;
                        string infPath = clsKey.GetValue(""InfPath"") as string;
                        if (infPath == null || !infPath.Equals(""vrd.inf"", StringComparison.OrdinalIgnoreCase))
                            return null;
                        if (clsKey.GetValue(""DriverVersion"") == null)
                            return null;
                    }

                    string propBase = @""SYSTEM\CurrentControlSet\Enum\PCI\"" + matchedDev + ""\\"" + matchedInst + @""\Properties\{a8b865dd-2e3d-4094-ad97-e593a70c75d6}"";
                    if (!HasRawValue(propBase + ""\\0002"", string.Empty) ||
                        !HasRawValue(propBase + ""\\0003"", string.Empty))
                        return null;

                    ResolvedTarget target = new ResolvedTarget();
                    target.Spec = spec;
                    target.DriverRelPath = matchedDrv;
                    target.PropertiesBaseKey = propBase;
                    return target;
                }
            }
        }
    }

    private static bool TryParseVpciSerial(string locationInfo, out uint serial)
    {
        serial = 0;
        if (string.IsNullOrWhiteSpace(locationInfo)) return false;
        const string marker = ""Serial "";
        int idx = locationInfo.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return false;
        int start = idx + marker.Length;
        while (start < locationInfo.Length && locationInfo[start] == ' ') start++;
        int end = start;
        while (end < locationInfo.Length && char.IsDigit(locationInfo[end])) end++;
        if (end <= start) return false;
        return uint.TryParse(locationInfo.Substring(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out serial);
    }

    private static bool IsValidDisplayDriverRelPath(string drv)
    {
        const string prefix = ""{4d36e968-e325-11ce-bfc1-08002be10318}\\"";
        if (drv.Length != prefix.Length + 4 || !drv.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;
        for (int i = prefix.Length; i < drv.Length; i++)
        {
            if (!char.IsDigit(drv[i])) return false;
        }
        return true;
    }

    private static void ApplyResolvedTargets(List<ResolvedTarget> resolved)
    {
        Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < resolved.Count; i++)
        {
            string k = resolved[i].DriverRelPath;
            int c;
            counts[k] = counts.TryGetValue(k, out c) ? c + 1 : 1;
        }

        using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        {
            for (int i = 0; i < resolved.Count; i++)
            {
                ResolvedTarget item = resolved[i];
                if (counts[item.DriverRelPath] != 1) continue;
                using (RegistryKey clsKey = hklm.OpenSubKey(@""SYSTEM\CurrentControlSet\Control\Class\"" + item.DriverRelPath, true))
                {
                    if (clsKey == null) continue;
                    clsKey.SetValue(""DriverDate"", item.Spec.DriverDate, RegistryValueKind.String);
                    clsKey.SetValue(""DriverDateData"", item.Spec.DateBytes, RegistryValueKind.Binary);
                    clsKey.SetValue(""DriverVersion"", item.Spec.DriverVersion, RegistryValueKind.String);
                }
                WriteRawValue(item.PropertiesBaseKey + ""\\0002"", string.Empty, DEVPROP_TYPE_FILETIME, item.Spec.DateBytes);
                byte[] verBytes = Encoding.Unicode.GetBytes(item.Spec.DriverVersion + ""\0"");
                WriteRawValue(item.PropertiesBaseKey + ""\\0003"", string.Empty, DEVPROP_TYPE_STRING, verBytes);
            }
        }
    }

    private static void EnablePrivileges()
    {
        IntPtr tok;
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out tok))
            return;
        try
        {
            string[] names = new string[] { ""SeBackupPrivilege"", ""SeRestorePrivilege"" };
            for (int i = 0; i < names.Length; i++)
            {
                long luid;
                if (LookupPrivilegeValueW(null, names[i], out luid))
                {
                    TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES();
                    tp.PrivilegeCount = 1;
                    tp.Privilege = new LUID_AND_ATTRIBUTES { Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
                    AdjustTokenPrivileges(tok, false, ref tp, 0u, IntPtr.Zero, IntPtr.Zero);
                }
            }
        }
        finally { CloseHandle(tok); }
    }

    private static bool HasRawValue(string subKey, string valueName)
    {
        IntPtr key;
        int err = RegOpenKeyExW(HKEY_LOCAL_MACHINE, subKey, REG_OPTION_BACKUP_RESTORE, KEY_READ_64, out key);
        if (err != 0) err = RegOpenKeyExW(HKEY_LOCAL_MACHINE, subKey, 0u, KEY_READ_64, out key);
        if (err != 0) return false;
        try
        {
            uint t;
            uint cb = 0;
            int q = RegQueryValueExW(key, valueName, 0, out t, IntPtr.Zero, ref cb);
            return q == 0 || q == 234;
        }
        finally { RegCloseKey(key); }
    }

    private static int WriteRawValue(string subKey, string valueName, uint valueType, byte[] data)
    {
        IntPtr key;
        uint disp;
        int err = RegCreateKeyExW(HKEY_LOCAL_MACHINE, subKey, 0, null, REG_OPTION_BACKUP_RESTORE, KEY_WRITE_64, IntPtr.Zero, out key, out disp);
        if (err != 0) err = RegCreateKeyExW(HKEY_LOCAL_MACHINE, subKey, 0, null, 0u, KEY_WRITE_64, IntPtr.Zero, out key, out disp);
        if (err != 0) return err;
        try { return RegSetValueExW(key, valueName, 0, valueType, data, (uint)data.Length); }
        finally { RegCloseKey(key); }
    }

    private static void CleanupSelf(string dataPath, string exePath)
    {
        try { if (File.Exists(dataPath)) File.Delete(dataPath); } catch { }
        try
        {
            string legacyPs1 = Path.Combine(Path.GetDirectoryName(exePath) ?? string.Empty, "".exhyperv-vgpu-meta-once.ps1"");
            if (File.Exists(legacyPs1)) File.Delete(legacyPs1);
        }
        catch { }

        bool deletedViaScm = false;
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm != IntPtr.Zero)
        {
            try
            {
                IntPtr svc = OpenServiceW(scm, ""ExHyperVVgpuMetaOnce"", SERVICE_DELETE_ACCESS);
                if (svc != IntPtr.Zero)
                {
                    try { deletedViaScm = DeleteService(svc); }
                    finally { CloseServiceHandle(svc); }
                }
            }
            finally { CloseServiceHandle(scm); }
        }

        if (!deletedViaScm)
        {
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                {
                    using (RegistryKey services = hklm.OpenSubKey(@""SYSTEM\CurrentControlSet\Services"", true))
                    {
                        if (services != null) services.DeleteSubKeyTree(""ExHyperVVgpuMetaOnce"", false);
                    }
                }
            }
            catch { }
        }

        try { MoveFileExW(exePath, null, MOVEFILE_DELAY_UNTIL_REBOOT); } catch { }
        try
        {
            string cmdExe = Path.Combine(Environment.SystemDirectory, ""cmd.exe"");
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = cmdExe;
            psi.Arguments = ""/d /c ping -n 2 127.0.0.1 >nul & del /f /q \"""" + exePath + ""\"" >nul 2>&1"";
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            Process.Start(psi);
        }
        catch { }
    }
}
";

        private static string ResolveActiveOfflineControlSet(RegistryKey systemRoot, string mountKeyName)
        {
            try
            {
                using RegistryKey? selectKey = SafeOfflineRegistry.OpenVerifiedSubKey(systemRoot, mountKeyName, "Select", writable: false);
                object? current = selectKey?.GetValue("Current");
                if (current is int number && number is >= 1 and <= 999)
                {
                    string candidate = $"ControlSet{number:000}";
                    using RegistryKey? check = SafeOfflineRegistry.OpenVerifiedSubKey(systemRoot, mountKeyName, candidate, writable: false);
                    if (check != null) return candidate;
                }
            }
            catch { }
            return "ControlSet001";
        }

        internal static bool ShouldSkipHostVendorProgramSubtree(
            string folderRelativePath,
            string subDirectoryRelativePath)
        {
            string normFolder = folderRelativePath
                .Trim()
                .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
                .Trim(Path.DirectorySeparatorChar);
            string normSub = subDirectoryRelativePath
                .Trim()
                .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
                .Trim(Path.DirectorySeparatorChar);

            // Guest ProgramData\NVIDIA Corporation\Drs is owned exclusively by offline Drs directory preparation
            // and guest NVAPI runtime; host nvtopps holds live host telemetry logs that do not belong in the guest.
            if (normFolder.Equals(@"ProgramData\NVIDIA Corporation", StringComparison.OrdinalIgnoreCase) &&
                (normSub.Equals("Drs", StringComparison.OrdinalIgnoreCase) ||
                 normSub.StartsWith(@"Drs\", StringComparison.OrdinalIgnoreCase) ||
                 normSub.Equals("nvtopps", StringComparison.OrdinalIgnoreCase) ||
                 normSub.StartsWith(@"nvtopps\", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            // Exclude host Intel Graphics Command Center service logs (GCC) and host installer logs (GFXInstaller)
            // while preserving clean application gaming profiles (AGS).
            if (normFolder.Equals(@"ProgramData\Intel", StringComparison.OrdinalIgnoreCase) &&
                (normSub.Equals("GCC", StringComparison.OrdinalIgnoreCase) ||
                 normSub.StartsWith(@"GCC\", StringComparison.OrdinalIgnoreCase) ||
                 normSub.Equals("GFXInstaller", StringComparison.OrdinalIgnoreCase) ||
                 normSub.StartsWith(@"GFXInstaller\", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            return false;
        }

        internal void PromoteBoundFile(
            GuestVolumeFiles volume,
            GpuDeploymentFileOperations files,
            string guestRoot,
            GpuBoundFilePromotion bound,
            GuestWindowsCapabilities? guestCapabilities = null,
            ConcurrentQueue<string>? warnings = null)
        {
            GuestVolumeFiles? prevVolume = _guestVolume.Value;
            GpuDeploymentFileOperations? prevFiles = _deploymentFiles.Value;
            GpuDriverPackagePlan? prevPlan = _activeDriverPackagePlan.Value;
            ConcurrentQueue<string>? prevWarnings = _linkWarnings.Value;
            try
            {
                _guestVolume.Value = volume;
                _deploymentFiles.Value = files;
                _activeDriverPackagePlan.Value = bound.PackagePlan;
                _linkWarnings.Value = warnings;
                LinkSingleFile(
                    guestRoot,
                    bound.Rule.SourceName,
                    bound.Rule.TargetName,
                    bound.Rule.TargetSubDir,
                    bound.Rule.Mode,
                    bound.Rule.PreferredPackageNames,
                    bound.Rule.RequirePreferredPackage,
                    bound.Rule.AllowAbsentInPackage,
                    guestCapabilities,
                    bound.Rule.UsePhysicalCopy);
            }
            finally
            {
                _guestVolume.Value = prevVolume;
                _deploymentFiles.Value = prevFiles;
                _activeDriverPackagePlan.Value = prevPlan;
                _linkWarnings.Value = prevWarnings;
            }
        }

        private void LinkSingleFile(
            string assignedDriveLetter,
            string sourceName,
            string targetName,
            string targetSubDir,
            GpuFilePromotionMode promotionMode = GpuFilePromotionMode.PreserveExisting,
            IReadOnlyCollection<string>? preferredPackageNames = null,
            bool requirePreferredPackage = false,
            bool allowAbsentInPackage = false,
            GuestWindowsCapabilities? guestCapabilities = null,
            bool usePhysicalCopy = false)
        {
            try
            {
                string guestRepo = Path.Combine(assignedDriveLetter, "Windows", "System32", "HostDriverStore", "FileRepository");
                string hostDestDir = Path.Combine(assignedDriveLetter, "Windows", targetSubDir);
                string hostLinkPath = ResolveGuestPromotionTarget(hostDestDir, targetName);

                // 完整 FileRepository 虽然已复制，但厂商固定映射只能在当前显卡的精确包集合中查找；
                // CopyToVm 调用会显式传入主包，AMD 的特定组件也会显式传入对应伴随包。
                // 这同时阻止旧版或其他显卡遗留在来宾 DriverStore 中的同名文件被误用，
                // Qualcomm 的 ARM64/x86/CHPE 子目录则随主包完整保留。
                GpuDriverPackagePlan? activePlan = _activeDriverPackagePlan.Value;
                IReadOnlyCollection<string>? effectivePackageNames =
                    preferredPackageNames ?? activePlan?.PackageNames;
                bool allowRepositoryFallback = activePlan == null && !requirePreferredPackage;

                var foundFiles = FindDriverSourceFiles(
                    guestRepo,
                    sourceName,
                    effectivePackageNames,
                    allowRepositoryFallback);
                if (foundFiles.Count == 0)
                {
                    if (!allowAbsentInPackage &&
                        (promotionMode != GpuFilePromotionMode.PreserveExisting || requirePreferredPackage))
                    {
                        string warning = $"[GPU Link] Required promotion source not found: {sourceName}.";
                        CoreDiagnostics.Report("PromotionSourceMissing");
                        _linkWarnings.Value?.Enqueue(warning);
                    }
                    return;
                }
                if (foundFiles.Count > 1)
                {
                    string warning = $"[GPU Link] Promotion source is ambiguous: {sourceName}.";
                    CoreDiagnostics.Report("PromotionSourceAmbiguous");
                    _linkWarnings.Value?.Enqueue(warning);
                    return;
                }

                FileInfo sourceFile = foundFiles[0];
                string hostSourceFile = sourceFile.FullName;
                string relativeSourcePath = Path.GetRelativePath(
                    Path.GetFullPath(assignedDriveLetter),
                    Path.GetFullPath(hostSourceFile));

                if (Path.IsPathRooted(relativeSourcePath) ||
                    relativeSourcePath.Equals("..", StringComparison.Ordinal) ||
                    relativeSourcePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    throw new IOException($"Driver source is outside the mounted guest volume: {hostSourceFile}");
                }

                string guestInternalTarget = Path.Combine(@"C:\", relativeSourcePath);

                string hostLinkDirectory = Path.GetDirectoryName(hostLinkPath)
                    ?? throw new IOException($"Invalid driver promotion target: {targetName}");
                var volume = _guestVolume.Value ?? throw new InvalidOperationException("Missing guest volume.");
                using var parents = volume.PinDirectory(hostLinkDirectory, create: true);
                using var sourceParents = volume.PinDirectory(sourceFile.DirectoryName!);
                using var sourcePin = volume.PinFile(hostSourceFile);
                if (guestCapabilities != null &&
                    !guestCapabilities.MatchesTargetSubDirBinaryArchitecture(targetSubDir, hostSourceFile))
                {
                    string warning = $"[GPU Link] Skipped architecture-mismatched promotion source ({sourceName} -> {targetSubDir}\\{targetName}).";
                    CoreDiagnostics.Report("PromotionSourceArchitectureMismatch");
                    _linkWarnings.Value?.Enqueue(warning);
                    return;
                }
                var files = _deploymentFiles.Value ?? throw new InvalidOperationException("Missing deployment context.");
                if (targetSubDir.Equals("System32", StringComparison.OrdinalIgnoreCase) ||
                    targetSubDir.Contains("SyChpe32", StringComparison.OrdinalIgnoreCase) ||
                    targetSubDir.Contains("SysWOW64", StringComparison.OrdinalIgnoreCase))
                {
                    files.PrepareDirectory(hostDestDir);
                }

                bool isReparsePoint = false;
                bool targetPathExists = false;
                bool targetIsDirectory = false;
                try
                {
                    FileAttributes targetAttrs = File.GetAttributes(hostLinkPath);
                    isReparsePoint = targetAttrs.HasFlag(FileAttributes.ReparsePoint);
                    targetIsDirectory = targetAttrs.HasFlag(FileAttributes.Directory);
                    targetPathExists = true;
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                catch (Exception diagnosticError) { CoreDiagnostics.Report("LinkAttributesReadFailed", error: diagnosticError); }

                if (isReparsePoint)
                {
                    if (targetIsDirectory)
                        throw new GuestVolumeBoundaryException(SR.Gpu_TargetUnverifiedDirectoryReparse(hostLinkPath));
                    string? existingLinkTarget = null;
                    try { existingLinkTarget = new FileInfo(hostLinkPath).LinkTarget; }
                    catch { existingLinkTarget = null; }
                    if (!usePhysicalCopy && string.Equals(existingLinkTarget, guestInternalTarget, StringComparison.OrdinalIgnoreCase)) return;
                    if (!IsConfirmedHostDriverLinkTarget(hostLinkPath, existingLinkTarget, assignedDriveLetter))
                        throw new GuestVolumeBoundaryException(SR.Gpu_TargetUnverifiedReparsePoint(hostLinkPath));
                }

                if (targetPathExists)
                {
                    if (targetIsDirectory)
                    {
                        string warning = $"[GPU Link] Refusing to replace directory {hostLinkPath}.";
                        CoreDiagnostics.Report("PromotionTargetIsDirectory");
                        _linkWarnings.Value?.Enqueue(warning);
                        return;
                    }

                    // 升级既有虚拟机时，只要目标改走实体拷贝且当前仍为已确认的 HostDriverStore 符号链接，必须迁移为只读实体副本。
                    bool shouldReplace = (isReparsePoint && usePhysicalCopy) || promotionMode switch
                    {
                        GpuFilePromotionMode.Overwrite => true,
                        GpuFilePromotionMode.WhenNewer => IsSourceNewerThanDestination(
                            sourceFile,
                            hostLinkPath,
                            isReparsePoint,
                            assignedDriveLetter),
                        // 保留原逻辑：普通来宾文件不动，但刷新旧版创建的错误链接。
                        _ => isReparsePoint
                    };

                    if (!shouldReplace) return;
                }

                if (usePhysicalCopy)
                    files.ReplaceWithCopy(hostSourceFile, hostLinkPath, targetPathExists, readOnly: true);
                else
                    files.ReplaceWithLink(hostLinkPath, guestInternalTarget, targetPathExists);
            }
            catch (Exception ex) when (!GuestVolumeBoundaryException.IsBoundaryFailure(ex))
            {
                string warning = $"[GPU Link] {sourceName}: {ex.Message}";
                CoreDiagnostics.Report("LinkPromotionFailed", error: ex);
                _linkWarnings.Value?.Enqueue(warning);
            }
        }

        private static string FormatDeploymentExceptionMessage(Exception exception)
        {
            if (exception is AggregateException aggregate)
            {
                var flattened = aggregate.Flatten();
                if (flattened.InnerExceptions.Count > 0)
                    return flattened.InnerExceptions[0].Message;
            }
            return exception.Message;
        }

        internal static bool IsConfirmedHostDriverLinkTarget(string hostLinkPath, string? linkTarget, string guestRoot)
        {
            if (string.IsNullOrWhiteSpace(linkTarget)) return false;

            string normalized = linkTarget.Trim().Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            string fullGuestRoot = Path.GetFullPath(guestRoot);
            string hostDriverStoreRoot = Path.GetFullPath(
                    Path.Combine(fullGuestRoot, "Windows", "System32", "HostDriverStore"))
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

            string resolved;
            if (Path.IsPathFullyQualified(normalized))
            {
                string? targetRoot = Path.GetPathRoot(normalized);
                if (string.IsNullOrEmpty(targetRoot)) return false;
                string relativeToDrive = Path.GetRelativePath(targetRoot, normalized);
                if (Path.IsPathRooted(relativeToDrive) ||
                    relativeToDrive.Equals("..", StringComparison.Ordinal) ||
                    relativeToDrive.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    return false;
                }
                resolved = Path.GetFullPath(Path.Combine(fullGuestRoot, relativeToDrive));
            }
            else if (!Path.IsPathRooted(normalized))
            {
                string linkDir = Path.GetDirectoryName(hostLinkPath) ?? fullGuestRoot;
                resolved = Path.GetFullPath(Path.Combine(linkDir, normalized));
            }
            else
            {
                return false;
            }

            return resolved.StartsWith(hostDriverStoreRoot, StringComparison.OrdinalIgnoreCase);
        }

        private static string ResolveGuestPromotionTarget(string destinationRoot, string targetName)
        {
            if (string.IsNullOrWhiteSpace(targetName))
                throw new IOException("Driver promotion target is empty.");

            string normalizedTarget = targetName.Trim()
                .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalizedTarget))
                throw new IOException($"Driver promotion target must be relative: {targetName}");

            string[] targetParts = normalizedTarget.Split(
                Path.DirectorySeparatorChar,
                StringSplitOptions.RemoveEmptyEntries);
            if (targetParts.Length == 0 ||
                targetParts.Any(part => part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            {
                throw new IOException($"Invalid driver promotion target: {targetName}");
            }

            string fullRoot = Path.GetFullPath(destinationRoot)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullTarget = Path.GetFullPath(Path.Combine(fullRoot, Path.Combine(targetParts)));
            if (!fullTarget.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Driver promotion target escapes the guest directory: {targetName}");

            return fullTarget;
        }

        private List<FileInfo> FindDriverSourceFiles(
            string guestRepo,
            string sourceName,
            IReadOnlyCollection<string>? preferredPackageNames,
            bool allowRepositoryFallback = true)
        {
            if (!Directory.Exists(guestRepo) || string.IsNullOrWhiteSpace(sourceName)) return new List<FileInfo>();

            string normalizedSource = sourceName.Trim()
                .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalizedSource))
                throw new IOException($"Driver source must be relative to FileRepository: {sourceName}");

            string[] sourceParts = normalizedSource.Split(
                Path.DirectorySeparatorChar,
                StringSplitOptions.RemoveEmptyEntries);
            if (sourceParts.Length == 0 || sourceParts.Any(part => part == "." || part == ".."))
                throw new IOException($"Invalid DriverStore source path: {sourceName}");

            var volume = _guestVolume.Value ?? throw new InvalidOperationException("Missing guest volume.");
            using var repository = volume.PinDirectory(guestRepo);
            var options = new System.IO.EnumerationOptions { RecurseSubdirectories = sourceParts.Length == 1,
                AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            var matches = new List<FileInfo>();

            void SearchPackageDirectories(IEnumerable<string> packageDirectories)
            {
                string relativeDirectory = Path.GetDirectoryName(normalizedSource) ?? string.Empty;
                string filePattern = Path.GetFileName(normalizedSource);

                foreach (string packageDirectory in packageDirectories)
                {
                    try
                    {
                        string searchRoot = Path.Combine(packageDirectory, relativeDirectory);
                        if (!Directory.Exists(searchRoot)) continue;
                        using var directory = volume.PinDirectory(searchRoot);
                        matches.AddRange(new DirectoryInfo(searchRoot).GetFiles(filePattern, options));
                    }
                    catch (UnauthorizedAccessException ex) { CoreDiagnostics.Report("PromotionSourceAccessDenied", error: ex); }
                    catch (DirectoryNotFoundException) { }
                }
            }

            if (preferredPackageNames != null && preferredPackageNames.Count > 0)
            {
                var preferredDirectories = preferredPackageNames
                    .Where(name => !string.IsNullOrWhiteSpace(name) && Path.GetFileName(name) == name)
                    .Select(name => Path.Combine(guestRepo, name));
                SearchPackageDirectories(preferredDirectories);
            }

            if (matches.Count == 0 && allowRepositoryFallback)
            {
                if (sourceParts.Length > 1)
                {
                    SearchPackageDirectories(Directory.EnumerateDirectories(guestRepo, "*", SearchOption.TopDirectoryOnly));
                }
                else
                {
                    matches.AddRange(new DirectoryInfo(guestRepo).GetFiles(normalizedSource, options));
                }
            }

            return matches
                .OrderBy(file => file.FullName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static bool IsSourceNewerThanDestination(
            FileInfo sourceFile,
            string destinationPath,
            bool destinationIsReparsePoint,
            string assignedDriveLetter)
        {
            try
            {
                string timestampPath = destinationPath;
                if (destinationIsReparsePoint)
                {
                    string? linkTarget = new FileInfo(destinationPath).LinkTarget;
                    if (string.IsNullOrWhiteSpace(linkTarget)) return true;

                    if (Path.IsPathFullyQualified(linkTarget))
                    {
                        string? targetRoot = Path.GetPathRoot(linkTarget);
                        if (string.IsNullOrEmpty(targetRoot)) return true;
                        string relativeTarget = Path.GetRelativePath(targetRoot, linkTarget);
                        timestampPath = Path.Combine(assignedDriveLetter, relativeTarget);
                    }
                    else
                    {
                        timestampPath = Path.GetFullPath(
                            Path.Combine(Path.GetDirectoryName(destinationPath) ?? assignedDriveLetter, linkTarget));
                    }

                    // 链接仍指向旧包或旧版错误源时必须刷新，不能只比较时间戳。
                    if (!Path.GetFullPath(timestampPath).Equals(
                            Path.GetFullPath(sourceFile.FullName),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                if (!File.Exists(timestampPath)) return true;

                string extension = Path.GetExtension(destinationPath);
                if (extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    FileVersionInfo sourceVersion = FileVersionInfo.GetVersionInfo(sourceFile.FullName);
                    FileVersionInfo destinationVersion = FileVersionInfo.GetVersionInfo(timestampPath);
                    int versionComparison = CompareFileVersions(sourceVersion, destinationVersion);
                    if (versionComparison != 0) return versionComparison > 0;
                }

                return sourceFile.LastWriteTimeUtc > File.GetLastWriteTimeUtc(timestampPath);
            }
            catch
            {
                // 无法确认旧目标版本时刷新链接，避免保留悬空或旧格式链接。
                return true;
            }
        }

        private static int CompareFileVersions(FileVersionInfo left, FileVersionInfo right)
        {
            int comparison = left.FileMajorPart.CompareTo(right.FileMajorPart);
            if (comparison != 0) return comparison;
            comparison = left.FileMinorPart.CompareTo(right.FileMinorPart);
            if (comparison != 0) return comparison;
            comparison = left.FileBuildPart.CompareTo(right.FileBuildPart);
            return comparison != 0
                ? comparison
                : left.FilePrivatePart.CompareTo(right.FilePrivatePart);
        }

        private async Task CopyVendorProgramFoldersAsync(
            IEnumerable<GpuDriverVendor> vendors,
            string assignedDriveLetter,
            GuestWindowsCapabilities? guestCapabilities,
            Action<string> log)
        {
            foreach (GpuProgramFolderSpec folder in GpuDriverPromotionBuilder.CollectVendorProgramFolders(vendors))
            {
                string normRel = folder.RelativePath
                    .Trim()
                    .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
                if (normRel.StartsWith(@"ProgramData\", StringComparison.OrdinalIgnoreCase) &&
                    guestCapabilities is { HasProgramData: false })
                {
                    continue;
                }

                if (normRel.StartsWith(@"Program Files (x86)\", StringComparison.OrdinalIgnoreCase) &&
                    guestCapabilities is { HasSysWow64: false } &&
                    !Directory.Exists(Path.Combine(assignedDriveLetter, "Program Files (x86)")))
                {
                    continue;
                }

                string targetPath = Path.Combine(assignedDriveLetter, folder.RelativePath);
                log?.Invoke(string.Format(Properties.Resources.Log_Gpu_Syncing, folder.SourcePath, targetPath));

                await CopyDirectoryTreeAsync(
                    folder.SourcePath,
                    targetPath,
                    readOnly: false,
                    shouldSkipSubdirectory: relSub => ShouldSkipHostVendorProgramSubtree(folder.RelativePath, relSub));
            }
        }

        #endregion
    }
}
