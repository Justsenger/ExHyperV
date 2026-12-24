using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using ExHyperV.Extensions;
using ExHyperV.Models;
using ExHyperV.Tools;
using Microsoft.Win32;

namespace ExHyperV.Services
{
    public partial class VmGpuService
    {
        // 资源锁按 Ordinal 升序嵌套：disk:* / image:* 之后获取 zz:drive-letter，防止并发同步挑中同一临时盘符。
        private const string DriveLetterResourceKey = "zz:drive-letter";

        private sealed class WindowsSyncContext(
            GuestVolumeFiles volume,
            GpuDeploymentFileOperations files,
            ConcurrentQueue<string>? warnings)
        {
            internal GuestVolumeFiles Volume { get; } = volume;
            internal GpuDeploymentFileOperations Files { get; } = files;
            internal ConcurrentQueue<string>? Warnings { get; } = warnings;
        }

        private sealed class WindowsSyncCleanupException(string message, Exception? inner = null)
            : IOException(message, inner);

        internal sealed class GpuDriverFullFallbackRequiredException(string reasonCode, string reason)
            : InvalidOperationException($"[GPU DriverStore] {reasonCode}: {reason}")
        {
            internal string ReasonCode { get; } = reasonCode;
            internal string Reason { get; } = reason;
        }

        private static readonly SecurityIdentifier BuiltinUsersSid =
            new(WellKnownSidType.BuiltinUsersSid, null);

        private static readonly SecurityIdentifier AllApplicationPackagesSid =
            new("S-1-15-2-1");

        /// <summary>
        /// 为来宾 <c>ProgramData\NVIDIA Corporation\Drs</c> 目录及已有 DRS 数据库/锁文件授予
        /// <c>BUILTIN\Users</c> 与 <c>ALL APPLICATION PACKAGES</c> 的可继承 Modify 权限，
        /// 避免非提权桌面应用（如 Blender）在 <c>nvoglv64.dll</c> 打开 <c>nvdrswr.lk</c>/<c>nvdrssel.bin</c>
        /// 时触发 <c>ACCESS_DENIED</c> 并静默退回默认 Auto（DXGI Layered Swapchain），导致全局
        /// <c>0x20D690F8 = 1 (Prefer native)</c> 失效。
        /// </summary>
        internal static void EnsureNvidiaDrsDirectoryPermissions(GuestVolumeFiles volume, string guestDrsDir)
        {
            using (volume.PinDirectory(guestDrsDir, create: true))
            {
                var dirInfo = new DirectoryInfo(guestDrsDir);
                DirectorySecurity dirAcl = dirInfo.GetAccessControl(AccessControlSections.Access);
                bool dirChanged = false;
                foreach (SecurityIdentifier sid in new[] { BuiltinUsersSid, AllApplicationPackagesSid })
                {
                    if (!HasAllowRights(dirAcl, sid, FileSystemRights.Modify,
                            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit))
                    {
                        dirAcl.AddAccessRule(new FileSystemAccessRule(
                            sid,
                            FileSystemRights.Modify,
                            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                            PropagationFlags.None,
                            AccessControlType.Allow));
                        dirChanged = true;
                    }
                }
                if (dirChanged)
                    dirInfo.SetAccessControl(dirAcl);

                foreach (string filePath in Directory.EnumerateFiles(guestDrsDir))
                {
                    FileAttributes attr = File.GetAttributes(filePath);
                    if ((attr & FileAttributes.ReparsePoint) != 0)
                        continue;

                    using (volume.PinFile(filePath, allowWrites: true))
                    {
                        var fileInfo = new FileInfo(filePath);
                        FileSecurity fileAcl = fileInfo.GetAccessControl(AccessControlSections.Access);
                        bool fileChanged = false;
                        foreach (SecurityIdentifier sid in new[] { BuiltinUsersSid, AllApplicationPackagesSid })
                        {
                            if (!HasAllowRights(fileAcl, sid, FileSystemRights.Modify, InheritanceFlags.None))
                            {
                                fileAcl.AddAccessRule(new FileSystemAccessRule(
                                    sid,
                                    FileSystemRights.Modify,
                                    AccessControlType.Allow));
                                fileChanged = true;
                            }
                        }
                        if (fileChanged)
                            fileInfo.SetAccessControl(fileAcl);
                    }
                }
            }
        }

        private static bool HasAllowRights(
            FileSystemSecurity security,
            SecurityIdentifier sid,
            FileSystemRights requiredRights,
            InheritanceFlags requiredInheritance)
        {
            foreach (FileSystemAccessRule rule in security.GetAccessRules(
                includeExplicit: true,
                includeInherited: true,
                targetType: typeof(SecurityIdentifier)).OfType<FileSystemAccessRule>())
            {
                if (rule.AccessControlType != AccessControlType.Allow)
                    continue;
                if (!sid.Equals(rule.IdentityReference))
                    continue;
                if ((rule.FileSystemRights & requiredRights) != requiredRights)
                    continue;
                if ((rule.InheritanceFlags & requiredInheritance) != requiredInheritance)
                    continue;
                return true;
            }
            return false;
        }

        private static GpuRegistryApplyOutcome ApplyOptionalRegistryEnhancement(
            WindowsSyncContext context,
            string hivePath,
            string mountKey,
            Action<RegistryKey> edit,
            Action<GpuRegistryApplyOutcome>? onStuckHive = null)
        {
            string configDirectory = Path.GetDirectoryName(hivePath)
                ?? throw new GuestVolumeBoundaryException(SR.Gpu_OfflineRegistryPathInvalid(hivePath));
            using var parents = context.Volume.PinDirectory(configDirectory);
            if (!File.Exists(hivePath))
            {
                string missingMsg = SR.Gpu_RegistryEnhancementFileMissingWarning(mountKey, hivePath, Path.GetFileName(hivePath));
                CoreDiagnostics.Report("RegistryEnhancementWarning", details: "stage=missing_hive");
                context.Warnings?.Enqueue(missingMsg);
                return new GpuRegistryApplyOutcome(GpuRegistryApplyStatus.SkippedOrPartialWarning, mountKey, hivePath);
            }

            using var hive = context.Volume.PinFile(hivePath, allowWrites: true);
            var logs = new List<Microsoft.Win32.SafeHandles.SafeFileHandle>();
            try
            {
                foreach (string log in Directory.EnumerateFiles(configDirectory, Path.GetFileName(hivePath) + ".*"))
                    logs.Add(context.Volume.PinFile(log, allowWrites: true));
                // 临时特权线程不继承 AsyncLocal，显式捕获恢复日志与警告队列引用。
                var warnings = context.Warnings;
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
            finally
            {
                foreach (var handle in logs) handle.Dispose();
            }
        }

        private static char GetFreeDriveLetter()
        {
            var usedLetters = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
            for (char c = 'Z'; c >= 'A'; c--)
            {
                if (!usedLetters.Contains(c))
                    return c;
            }
            throw new IOException(Properties.Resources.Error_NoAvailableDriveLetters);
        }

        #region Windows 驱动环境注入
        /// <summary>向指定离线 Windows 系统分区同步宿主 GPU 驱动包及相关文件。</summary>
        /// <param name="vmId">已关闭的目标虚拟机的稳定 GUID。</param>
        /// <param name="gpuInstancePath">宿主 GPU 设备实例或分区资源路径。</param>
        /// <param name="gpuManu">GPU 芯片商名称，用于厂商相关文件处理。</param>
        /// <param name="selectedPartition">同一虚拟机由 ScanVmPartitionsAsync 产生的分区；磁盘来源不得改写。执行前重新核对挂接关系与物理盘身份。</param>
        /// <param name="progressCallback">可选的进展文本回调，应快速返回且不抛出异常；界面更新需调度到界面线程。</param>
        /// <returns>主要驱动同步是否成功及消息；可选文件和注册表增强问题通过 progressCallback 报告警告，不单独使主流程失败。</returns>
        /// <remarks>会临时挂载 VHD 或断开物理盘直通、联机并分配盘符。同磁盘或映像的 Core 操作跨进程排队，锁覆盖使用、卸载及重接；重接后再次恢复原宿主磁盘状态，覆盖期间的外部状态修改，身份不符时停止恢复。注册表增强的加载、写入或卸载失败仅告警，继续部署及原磁盘恢复流程；调用方需提供 progressCallback 接收这些警告。磁盘清理或重接失败返回 CleanupRequired，并保留业务错误；不回滚已复制驱动文件。</remarks>
        /// <editentry label="部署 Windows GPU 驱动" category="GPU"/>
        public async Task<ApiResponse> SyncWindowsDriversAsync(
            Guid vmId,
            string gpuInstancePath,
            string gpuManu,
            DiskPartitionInfo selectedPartition,
            Action<string>? progressCallback = null)
        {
            string rawPath = gpuInstancePath ?? string.Empty;
            string matchedInstanceId = rawPath;
            string matchedDriverVersion = string.Empty;
            if (!string.IsNullOrWhiteSpace(rawPath))
            {
                var hosts = await HostGpuService.GetHostGpusAsync().ConfigureAwait(false);
                if (hosts.HasData)
                {
                    string norm = NormalizeAssignmentDeviceId(rawPath);
                    var hostMatch = hosts.Data!.FirstOrDefault(h =>
                        string.Equals(NormalizeAssignmentDeviceId(h.InstanceId), norm, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(NormalizeAssignmentDeviceId(h.PartitionableGpuPath), norm, StringComparison.OrdinalIgnoreCase));
                    if (hostMatch != null)
                    {
                        matchedInstanceId = hostMatch.InstanceId;
                        matchedDriverVersion = hostMatch.DriverVersion;
                    }
                }
            }

            var gpus = new[]
            {
                new HostGpuInfo
                {
                    InstanceId = matchedInstanceId,
                    PartitionableGpuPath = rawPath,
                    Manu = gpuManu ?? string.Empty,
                    DriverVersion = matchedDriverVersion
                }
            };
            var result = await SyncWindowsDriversCoreAsync(vmId, gpus, selectedPartition, progressCallback).ConfigureAwait(false);
            if (result.Success && !string.IsNullOrWhiteSpace(matchedInstanceId) && !string.IsNullOrWhiteSpace(matchedDriverVersion))
            {
                var meta = await VmMetadataService.UpsertGpuDriverVersionsAsync(vmId, [(matchedInstanceId, matchedDriverVersion)]).ConfigureAwait(false);
                if (!meta.Success)
                {
                    CoreDiagnostics.Report("GpuDriverMetadataUpdateFailed", details: $"vm={vmId:D}, error={meta.Error}");
                    progressCallback?.Invoke(SR.Gpu_OptionalMetadataUpdateFailed(meta.Error));
                }
            }
            return result;
        }

        internal GpuQuotaExecutionResult? LastGpuQuotaResult { get; private set; }
        internal GpuCountersExecutionResult? LastGpuCountersResult { get; private set; }

        internal async Task<ApiResponse> SyncWindowsDriversCoreAsync(
            Guid vmId,
            IReadOnlyList<HostGpuInfo> gpus,
            DiskPartitionInfo selectedPartition,
            Action<string>? progressCallback = null,
            GpuQuotaFlow quotaFlow = GpuQuotaFlow.Install,
            IReadOnlyList<GpuQuotaItem>? requestedQuotas = null,
            GpuQuotaExtensionCoordinator? quotaCoordinator = null,
            bool allowFullRepositoryFallback = false,
            bool deployGpuCounters = true,
            GpuCountersExtensionCoordinator? countersCoordinator = null)
        {
            LastGpuQuotaResult = null;
            LastGpuCountersResult = null;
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
                Path = selectedPartition.IsPhysicalDisk ? string.Empty : selectedPartition.DiskPath,
                PhysicalDiskNumber = selectedPartition.IsPhysicalDisk ? int.Parse(selectedPartition.DiskPath) : 0
            };

            try
            {
                return await InjectWindowsDriversAsync(vmId, diskTarget, selectedPartition, gpus, progressCallback,
                    quotaFlow, requestedQuotas, quotaCoordinator, allowFullRepositoryFallback,
                    deployGpuCounters, countersCoordinator);
            }
            catch (GpuDriverFullFallbackRequiredException ex) { return ApiResponse.Fail(ex.Message, exception: ex, kind: ApiErrorKind.OperationFailed); }
            catch (OperationOutcomeUnknownException ex) { return ex.Result; }
            catch (OfflineHiveStillMountedException ex) { return ApiResponse.Fail(ex.Message, exception: ex, kind: ApiErrorKind.CleanupRequired); }
            catch (WindowsSyncCleanupException ex) { return ApiResponse.Fail(ex.Message, exception: ex, kind: ApiErrorKind.CleanupRequired); }
            catch (Exception ex)
            {
                bool needsCleanup = GpuRecoveryJournal.Current?.NeedsCleanup == true;
                return ApiResponse.Fail(ex.Message, exception: ex, kind: needsCleanup ? ApiErrorKind.CleanupRequired : ApiErrorKind.OperationFailed);
            }
        }

        private async Task<ApiResponse> InjectWindowsDriversAsync(
            Guid vmId, VmDiskTarget diskTarget, DiskPartitionInfo partition, IReadOnlyList<HostGpuInfo> gpus,
            Action<string>? progressCallback = null,
            GpuQuotaFlow quotaFlow = GpuQuotaFlow.Install,
            IReadOnlyList<GpuQuotaItem>? requestedQuotas = null,
            GpuQuotaExtensionCoordinator? quotaCoordinator = null,
            bool allowFullRepositoryFallback = false,
            bool deployGpuCounters = true,
            GpuCountersExtensionCoordinator? countersCoordinator = null)
        {
            if (diskTarget.IsPhysical)
                return await HostDiskService.WithDiskLockAsync(diskTarget.PhysicalDiskNumber, async () =>
                {
                    await VerifyDiskTargetAsync(vmId, diskTarget);
                    return await InjectWindowsDriversCoreAsync(vmId, diskTarget, partition, gpus, -1, progressCallback,
                        quotaFlow, requestedQuotas, quotaCoordinator, allowFullRepositoryFallback,
                        deployGpuCounters, countersCoordinator);
                });
            var cleanup = new List<ApiResponse>();
            ApiResponse result;
            try
            {
                result = await WithTemporaryImageAsync(vmId, diskTarget, false,
                    number => InjectWindowsDriversCoreAsync(vmId, diskTarget, partition, gpus, number, progressCallback,
                        quotaFlow, requestedQuotas, quotaCoordinator, allowFullRepositoryFallback,
                        deployGpuCounters, countersCoordinator),
                    cleanup.Add);
            }
            catch (Exception error)
            {
                if (error is OperationOutcomeUnknownException || cleanup.Any(item => item.ErrorKind == ApiErrorKind.OutcomeUnknown))
                    throw new OperationOutcomeUnknownException(ApiResponse.Fail(string.Join(Environment.NewLine,
                        new[] { error.Message }.Concat(cleanup.Select(item => item.Error))), exception: error, kind: ApiErrorKind.OutcomeUnknown));
                if (error is OfflineHiveStillMountedException)
                    throw;
                if (cleanup.Count > 0)
                    throw new WindowsSyncCleanupException(
                        string.Join(Environment.NewLine, new[] { error.Message }.Concat(cleanup.Select(item => item.Error))),
                        error);
                throw;
            }
            if (cleanup.Any(item => item.ErrorKind == ApiErrorKind.OutcomeUnknown))
                throw new OperationOutcomeUnknownException(ApiResponse.Fail(string.Join(Environment.NewLine,
                    (result.Success ? Enumerable.Empty<string>() : new[] { result.Error }).Concat(cleanup.Select(item => item.Error))), kind: ApiErrorKind.OutcomeUnknown));
            if (cleanup.Count > 0)
                throw new WindowsSyncCleanupException(string.Join(Environment.NewLine,
                    (result.Success ? Enumerable.Empty<string>() : new[] { result.Error }).Concat(cleanup.Select(item => item.Error))));
            return result;
        }

        private async Task<ApiResponse> InjectWindowsDriversCoreAsync(
            Guid vmId, VmDiskTarget diskTarget, DiskPartitionInfo partition, IReadOnlyList<HostGpuInfo> gpus,
            int mountedDiskNumber, Action<string>? progressCallback,
            GpuQuotaFlow quotaFlow = GpuQuotaFlow.Install,
            IReadOnlyList<GpuQuotaItem>? requestedQuotas = null,
            GpuQuotaExtensionCoordinator? quotaCoordinator = null,
            bool allowFullRepositoryFallback = false,
            bool deployGpuCounters = true,
            GpuCountersExtensionCoordinator? countersCoordinator = null)
        {
            string? assignedDriveLetter = null;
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

            void Log(string msg) => progressCallback?.Invoke(msg);
            ApiResponse Failure(string message, ApiErrorKind kind = ApiErrorKind.OperationFailed)
            {
                operationFailure = message;
                return ApiResponse.Fail(message, kind: kind);
            }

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
                        return Failure(SR.Gpu_PhysicalDiskIdentityChangedRescan, ApiErrorKind.Conflict);
                    GpuDiskRecovery.DiskState(vmId, originalPhysicalDisk);
                    var detachResult = await VmStorageService.DetachPhysicalDiskUnderLockAsync(vmId, ToDiskInfo(originalPhysicalDisk),
                        (slot, controllerId) =>
                        {
                            savedControllerId = controllerId;
                            GpuDiskRecovery.Attachment(vmId, originalPhysicalDisk, slot, controllerId);
                        });
                    OperationOutcomeUnknownException.ThrowIfUnknown(detachResult);
                    if (!detachResult.Success)
                        return Failure(string.IsNullOrWhiteSpace(detachResult.Error)
                            ? Properties.Resources.Error_Gpu_DiskNotFound
                            : detachResult.Error, detachResult.ErrorKind);
                    savedCtrlType = detachResult.Data!.ControllerType;
                    savedCtrlNum = detachResult.Data!.ControllerNumber;
                    savedCtrlLoc = detachResult.Data!.Location;
                    detachSuccess = true;

                    var online = await HostDiskService.SetDiskOfflineStatusCoreAsync(hostDiskNumber, false);
                    OperationOutcomeUnknownException.ThrowIfUnknown(online);
                    if (!online.Success) return Failure(online.Error, online.ErrorKind);
                    var writable = await HostDiskService.SetDiskReadOnlyCoreAsync(hostDiskNumber, false);
                    OperationOutcomeUnknownException.ThrowIfUnknown(writable);
                    if (!writable.Success) return Failure(writable.Error, writable.ErrorKind);
                }
                else
                {
                    hostDiskNumber = mountedDiskNumber;
                    if (partition.ScannedImageIdentity == null || partition.ScannedImageIdentity != HostDiskResource.Image(diskTarget.Path))
                        return Failure(SR.Gpu_ScannedDiskNotOwnedByTargetVm, ApiErrorKind.Conflict);
                }

                var mounted = await ReadMountedGpuPartitionsAsync(hostDiskNumber, CancellationToken.None);
                if (mounted.Count(p => p.PartitionNumber == partition.PartitionNumber &&
                    p.PartitionGuid == partition.PartitionGuid && p.StartLba == partition.StartLba &&
                    p.SizeInBytes == partition.SizeInBytes && p.OsType == OperatingSystemType.Windows) != 1)
                    return Failure(Properties.Resources.Gpu_InvalidPartition, ApiErrorKind.Conflict);

                Log(string.Format(Properties.Resources.Msg_Gpu_AssignTempDrive, hostDiskNumber, partition.PartitionNumber));

                var (suggestedLetter, createdLetterRecovery, assignResult) =
                    await HostResourceLock.RunAsync(DriveLetterResourceKey, async () =>
                    {
                        char letter = GetFreeDriveLetter();
                        GpuRecoveryWork? recovery = await GpuDiskRecovery.DriveLetterAsync(
                            vmId, hostDiskNumber, partition.PartitionNumber, letter,
                            isPhysical ? null : diskTarget.Path);
                        var assign = await HostDiskService.AssignPartitionDriveLetterCoreAsync(hostDiskNumber, partition.PartitionNumber, letter);
                        return (letter, recovery, assign);
                    });
                letterRecovery = createdLetterRecovery;
                OperationOutcomeUnknownException.ThrowIfUnknown(assignResult);
                if (!assignResult.Success)
                {
                    letterRecovery?.Finish();
                    return Failure(string.Format(
                        Properties.Resources.Error_Gpu_InjectFailed,
                        string.IsNullOrWhiteSpace(assignResult.Error)
                            ? Properties.Resources.Error_Gpu_AssignDriveLetterFailed
                            : assignResult.Error));
                }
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

                if (!Directory.Exists(Path.Combine(guestRoot, "Windows", "System32")))
                    return Failure(string.Format(Properties.Resources.Error_Gpu_InvalidSystemPart, guestRoot));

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

                string destFolder = Path.Combine(guestRoot, "Windows", "System32", "HostDriverStore", "FileRepository");

                (GuestWindowsCapabilities guestCaps, GpuWindowsMergedPlan mergedPlan) = await Task.Run(() =>
                {
                    GuestWindowsCapabilities caps = GuestWindowsCapabilities.Inspect(volume);
                    List<GpuWindowsVendorPlan> vendorPlans = packagePlans
                        .Select(GpuWindowsVendorProfileRegistry.CaptureHostPlan)
                        .ToList();
                    GpuWindowsMergedPlan merged = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, vendorPlans);
                    return (caps, merged);
                });

                using var update = new GpuDriverStoreUpdate(volume, destFolder, Log);
                if (Directory.Exists(destFolder))
                {
                    var adapters = await TryGetVmGpuAdaptersAsync(vmId);
                    if (adapters.Success && adapters.Adapters.Count != 0)
                    {
                        var meta = await VmMetadataService.ReadAsync(vmId);
                        if (meta.HasData)
                        {
                            try
                            {
                                update.UsePreviousAssignments(BuildGpuAssignments(adapters.Adapters, gpus,
                                    VmMetadataService.ParseGpuDriversMap(meta.Data)));
                            }
                            catch (Exception error) when (error is InvalidDataException or System.Text.Json.JsonException)
                            {
                                CoreDiagnostics.Report("GpuDriverMetadataMalformed", error: error, vmId: vmId);
                            }
                        }
                    }
                }
                var context = new WindowsSyncContext(volume, new GpuDeploymentFileOperations(volume, linkWarnings.Enqueue, update), linkWarnings);
                Log(Properties.Resources.Msg_Gpu_SyncingFiles);
                foreach (var repoGroup in packagePlans.GroupBy(p => Path.GetFullPath(p.HostFileRepository), StringComparer.OrdinalIgnoreCase))
                {
                    await CopyDriverRepositoryAsync(context.Volume, repoGroup.Key, destFolder, repoGroup.ToList(), mergedPlan, Log, update, allowFullRepositoryFallback);
                }

                bool registryApplied = true;
                bool hasDisplayGpu = packagePlans.Any(plan => !plan.IsComputeAccelerator);
                int? vmProcessorCount = null;
                if (hasDisplayGpu)
                {
                    try
                    {
                        var procResp = await VmProcessorService.GetVmProcessorAsync(vmId).ConfigureAwait(false);
                        if (procResp.HasData && procResp.Data.Values.Count > 0)
                        {
                            vmProcessorCount = GpuWindowsPlanMergerAndExecutor.ComputeEffectiveVmProcessorCount(
                                procResp.Data.Values.Count,
                                procResp.Data.Values.Limit);
                        }
                    }
                    catch { }
                }

                await Task.Run(() =>
                {
                    foreach (GpuBoundFilePromotion bound in mergedPlan.FilePromotions)
                    {
                        try
                        {
                            LinkSingleFile(
                                context,
                                bound.PackagePlan,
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
                                EnsureNvidiaDrsDirectoryPermissions(volume, guestDrsDir);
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
                        // 仅允许为已验证的 NVIDIA NGX 主驱动包建立 DriverStore\FileRepository -> HostDriverStore 兼容目录联接。
                        // 严禁扩展到 AMD / Intel / Qualcomm / NPU：例如 AMD 注册表 UserModeDListDriverName 指向裸 DriverStore
                        // 路径下的 amdhdl64.dll，若建立联接会被客体 LogonUI.exe (DXGI) 加载并发送含裸客体 VA 的 D3DKMTEscape
                        // 0x03002A03，直接触发宿主机 amdkmdag.sys 蓝屏（0x0000007E / 0xC0000005）。
                        if (ngxFilesVerifiedInGuest)
                        {
                            try
                            {
                                string guestDriverStoreRepo = Path.Combine(guestRoot, "Windows", "System32", "DriverStore", "FileRepository");
                                GuestDirectoryJunctionStatus juncStatus = volume.EnsureHostDriverStoreJunction(
                                    guestDriverStoreRepo,
                                    mergedPlan.NvidiaNgxSpec.PrimaryPackageName,
                                    useBackupRestorePrivilege: true);
                                if (juncStatus == GuestDirectoryJunctionStatus.Created)
                                    update.TrackNewJunction(mergedPlan.NvidiaNgxSpec.PrimaryPackageName);
                                Log($"[GPU NGX] DriverStore compatibility junction ({mergedPlan.NvidiaNgxSpec.PrimaryPackageName}): {juncStatus}.");
                            }
                            catch (Exception ex) when (!GuestVolumeBoundaryException.IsBoundaryFailure(ex))
                            {
                                Log($"[GPU Optional] DriverStore compatibility junction skipped ({mergedPlan.NvidiaNgxSpec.PrimaryPackageName}): {ex.Message}");
                            }
                        }
                    }

                    bool needNvidiaNativePresent = mergedPlan.NvidiaDrsSpec != null && drsDirectoryPreparedInGuest;
                    int? guestBuildNumber = null;
                    GpuWindowsPlanMergerAndExecutor.EnhancedSessionPolicyRecommendation? enhancedSessionRecommendation = null;

                    int? hostDisplayRefreshRateHz = null;
                    GpuDriverVendor primaryDisplayVendor = GpuDriverVendor.Unknown;
                    bool hasNvidiaDisplayGpu = false;
                    bool hasAmdDisplayGpu = false;
                    bool hasUnsupportedHevcDisplayGpu = false;
                    bool hasHardwareAvcEncoderMft = false;
                    bool hasHardwareHevcEncoderMft = false;
                    if (hasDisplayGpu)
                    {
                        var displayPlans = packagePlans.Where(plan => !plan.IsComputeAccelerator).ToArray();
                        hasNvidiaDisplayGpu = displayPlans.Any(plan => plan.Vendor == GpuDriverVendor.Nvidia);
                        hasAmdDisplayGpu = displayPlans.Any(plan => plan.Vendor == GpuDriverVendor.Amd);
                        hasUnsupportedHevcDisplayGpu = displayPlans.Any(plan =>
                            plan.Vendor != GpuDriverVendor.Nvidia && plan.Vendor != GpuDriverVendor.Amd);
                        primaryDisplayVendor = hasNvidiaDisplayGpu
                            ? GpuDriverVendor.Nvidia
                            : hasAmdDisplayGpu
                                ? GpuDriverVendor.Amd
                                : displayPlans[0].Vendor;
                        hasHardwareAvcEncoderMft = GpuWindowsPlanMergerAndExecutor.HasHardwareAvcEncoderMft(mergedPlan);
                        hasHardwareHevcEncoderMft = GpuWindowsPlanMergerAndExecutor.HasHardwareHevcEncoderMft(mergedPlan);
                        hostDisplayRefreshRateHz = Win32Api.TryGetHostMaxDisplayRefreshRateHz();
                    }

                    IReadOnlySet<string> retiredHostPackages = update.PreviewRetirablePackages();
                    bool hasSoftwareWork = GpuWindowsPlanMergerAndExecutor.HasSoftwareCustomizations(mergedPlan) ||
                                           hasDisplayGpu ||
                                           retiredHostPackages.Count > 0;
                    bool hasSystemWork = GpuWindowsPlanMergerAndExecutor.HasSystemCustomizations(mergedPlan) ||
                                         hasDisplayGpu ||
                                         needNvidiaNativePresent ||
                                         retiredHostPackages.Count > 0;
                    if (hasSoftwareWork || hasSystemWork)
                        Log(Properties.Resources.Msg_Gpu_InjectingReg);

                    // 先挂载 SOFTWARE Hive，在同一次挂载内读取来宾 Build 号，再结合宿主机刷新率、虚拟机 vCPU 与显卡能力推导自适应增强会话策略。
                    if (hasSoftwareWork)
                    {
                        string softwareHiveFile = Path.Combine(guestRoot, "Windows", "System32", "Config", "SOFTWARE");
                        string softMountKey = $"ExHyperVOfflineSoftware_{Guid.NewGuid():N}";
                        registryApplied &= ApplyOptionalRegistryEnhancement(
                            context,
                            softwareHiveFile,
                            softMountKey,
                            offlineSoftware =>
                            {
                                guestBuildNumber = GpuWindowsPlanMergerAndExecutor.TryReadGuestWindowsBuildNumber(
                                    offlineSoftware,
                                    softMountKey);
                                if (GpuWindowsPlanMergerAndExecutor.HasSoftwareCustomizations(mergedPlan) || retiredHostPackages.Count > 0)
                                {
                                    GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(
                                        offlineSoftware,
                                        softMountKey,
                                        mergedPlan,
                                        ngxFilesVerifiedInGuest,
                                        drsDirectoryPreparedInGuest,
                                        guestBuildNumber,
                                        retiredHostPackages);
                                }
                                if (hasDisplayGpu)
                                {
                                    enhancedSessionRecommendation = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                                        new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                                            GuestBuildNumber: guestBuildNumber,
                                            HostDisplayRefreshRateHz: hostDisplayRefreshRateHz,
                                            VmProcessorCount: vmProcessorCount,
                                            PrimaryDisplayVendor: primaryDisplayVendor,
                                            HasHardwareAvcEncoderMft: hasHardwareAvcEncoderMft,
                                            HasNvidiaDisplayGpu: hasNvidiaDisplayGpu,
                                            HasHardwareHevcEncoderMft: hasHardwareHevcEncoderMft,
                                            HasUnsupportedHevcDisplayGpu: hasUnsupportedHevcDisplayGpu,
                                            HasAmdDisplayGpu: hasAmdDisplayGpu));
                                    Log($"[GPU RDP] {enhancedSessionRecommendation.Summary}");
                                    GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSoftwarePolicies(
                                        offlineSoftware,
                                        softMountKey,
                                        enhancedSessionRecommendation);
                                }
                            },
                            onStuckHive: stuckHives.Add).Status == GpuRegistryApplyStatus.Applied;
                    }

                    if (hasSystemWork)
                    {
                        string systemHiveFile = Path.Combine(guestRoot, "Windows", "System32", "Config", "SYSTEM");
                        string sysMountKey = $"ExHyperVOfflineSystem_{Guid.NewGuid():N}";
                        int updatedVgpuSlots = 0;
                        registryApplied &= ApplyOptionalRegistryEnhancement(
                            context,
                            systemHiveFile,
                            sysMountKey,
                            offlineSystem =>
                            {
                                if (GpuWindowsPlanMergerAndExecutor.HasSystemCustomizations(mergedPlan) || retiredHostPackages.Count > 0)
                                {
                                    updatedVgpuSlots = GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(
                                        offlineSystem,
                                        sysMountKey,
                                        mergedPlan,
                                        warn => linkWarnings.Enqueue(warn),
                                        guestBuildNumber,
                                        retiredHostPackages);
                                }
                                if (hasDisplayGpu)
                                {
                                    if (enhancedSessionRecommendation == null)
                                    {
                                        enhancedSessionRecommendation = GpuWindowsPlanMergerAndExecutor.RecommendEnhancedSessionPolicy(
                                            new GpuWindowsPlanMergerAndExecutor.EnhancedSessionRecommendationInput(
                                                GuestBuildNumber: guestBuildNumber,
                                                HostDisplayRefreshRateHz: hostDisplayRefreshRateHz,
                                                VmProcessorCount: vmProcessorCount,
                                                PrimaryDisplayVendor: primaryDisplayVendor,
                                                HasHardwareAvcEncoderMft: hasHardwareAvcEncoderMft,
                                                HasNvidiaDisplayGpu: hasNvidiaDisplayGpu,
                                                HasHardwareHevcEncoderMft: hasHardwareHevcEncoderMft,
                                                HasUnsupportedHevcDisplayGpu: hasUnsupportedHevcDisplayGpu,
                                                HasAmdDisplayGpu: hasAmdDisplayGpu));
                                        Log($"[GPU RDP] {enhancedSessionRecommendation.Summary}");
                                    }
                                    GpuWindowsPlanMergerAndExecutor.ApplyEnhancedSessionSystemPolicies(
                                        offlineSystem,
                                        sysMountKey,
                                        enhancedSessionRecommendation);
                                }
                                IReadOnlyList<GpuVgpuDriverMetadataSpec> vgpuSpecs =
                                    mergedPlan.VgpuMetadataSpecs ?? Array.Empty<GpuVgpuDriverMetadataSpec>();
                                if (vgpuSpecs.Count > 0 || needNvidiaNativePresent)
                                {
                                    ScheduleVgpuMetadataOnce(
                                        volume,
                                        offlineSystem,
                                        sysMountKey,
                                        vgpuSpecs,
                                        updatedVgpuSlots,
                                        ensureNvidiaNativePresent: needNvidiaNativePresent,
                                        guestBuildNumber: guestBuildNumber);
                                }
                            },
                            onStuckHive: stuckHives.Add).Status == GpuRegistryApplyStatus.Applied;
                    }
                });

                update.Commit(retire: registryApplied && stuckHives.Count == 0);
                if (registryApplied && stuckHives.Count == 0 && hasDisplayGpu)
                {
                    await RunGpuQuotaCooperativeStepAsync(
                        vmId, volume, gpus, packagePlans, update, quotaFlow, requestedQuotas, quotaCoordinator, Log).ConfigureAwait(false);
                    if (deployGpuCounters)
                    {
                        await RunGpuCountersCooperativeStepAsync(
                            vmId, volume, countersCoordinator, Log).ConfigureAwait(false);
                    }
                }
                return ApiResponse.Ok();
            }
            catch (GpuDriverFullFallbackRequiredException)
            {
                throw;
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
                while (linkWarnings.TryDequeue(out string? warning))
                {
                    try { Log(warning); }
                    catch (Exception diagnosticError) { CoreDiagnostics.Report("WarningObserverFailed", error: diagnosticError); }
                }

                var cleanupErrors = new List<string>();
                bool hasStuckHive = stuckHives.Count > 0;
                foreach (GpuRegistryApplyOutcome stuck in stuckHives)
                {
                    cleanupErrors.Add(SR.Gpu_OfflineRegistryUnloadPendingDiskHeld(stuck.MountKey, stuck.UnloadError));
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
                        var remountResult = await VmStorageService.AddDriveUnderLockAsync(vmId, new VmStorageAddRequest
                        {
                            ControllerType = savedCtrlType,
                            ControllerNumber = savedCtrlNum,
                            Location = savedCtrlLoc,
                            ExpectedControllerId = savedControllerId,
                            DriveType = "HardDisk",
                            PathOrNumber = hostDiskNumber.ToString(),
                            IsPhysical = true,
                            PhysicalDisk = ToDiskInfo(originalPhysicalDisk!)
                        });
                        mutationUnknown |= remountResult.ErrorKind == ApiErrorKind.OutcomeUnknown;
                        if (!remountResult.Success) cleanupErrors.Add(SR.Gpu_PhysicalDiskReattachFailed + remountResult.Error);
                    }
                    catch (Exception ex) { cleanupErrors.Add(SR.Gpu_PhysicalDiskReattachFailed + ex.Message); }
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
                    if (operationFailure != null) cleanupErrors.Insert(0, operationFailure);
                    throw new WindowsSyncCleanupException(string.Join(Environment.NewLine, cleanupErrors), operationException);
                }
            }
        }

        private static HostDiskInfo ToDiskInfo(HostDiskSnapshot snapshot) => new()
        {
            Number = snapshot.Number,
            UniqueId = snapshot.UniqueId,
            SerialNumber = snapshot.SerialNumber,
            SizeBytes = snapshot.SizeBytes
        };

        internal static async Task CopyDriverRepositoryAsync(
            GuestVolumeFiles volume,
            string hostFileRepository,
            string guestFileRepository,
            IReadOnlyList<GpuDriverPackagePlan> packagePlans,
            GpuWindowsMergedPlan mergedPlan,
            Action<string> log,
            GpuDriverStoreUpdate? transaction = null,
            bool allowFullRepositoryFallback = false)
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

            if (closure.Mode == GpuDriverClosureMode.Unresolved)
            {
                if (closure.AllowsFullRepositoryFallback)
                {
                    if (!allowFullRepositoryFallback)
                        throw new GpuDriverFullFallbackRequiredException(closure.ReasonCode, closure.Reason);
                    closure = closure with { Mode = GpuDriverClosureMode.FullRepositoryFallback };
                }
                else
                {
                    throw new InvalidOperationException($"[GPU DriverStore] {closure.ReasonCode}: {closure.Reason}");
                }
            }

            using var standalone = transaction == null ? new GpuDriverStoreUpdate(volume, guestFileRepository, log) : null;
            var update = transaction ?? standalone!;
            update.RecordSelection(closure);
            IEnumerable<string> packages = closure.SelectedPackageDirectories;
            if (closure.Mode == GpuDriverClosureMode.FullRepositoryFallback)
            {
                log($"[GPU DriverStore] FullRepositoryFallback reason={closure.ReasonCode}: {closure.Reason}");
                packages = new DirectoryInfo(hostFileRepository).EnumerateDirectories()
                    .Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint)).Select(d => d.Name);
            }
            else
                log($"[GPU DriverStore] MinimalClosure packages={closure.SelectedPackageDirectories.Count}, skipped={Math.Max(0, totalPackages - closure.SelectedPackageDirectories.Count)}, total={totalPackages}");

            foreach (string packageName in packages)
                await update.InstallAsync(Path.Combine(hostFileRepository, packageName), packageName,
                    (source, destination) => CopyDirectoryTreeAsync(volume, source, destination, readOnly: true, log: log));
            standalone?.Commit();
        }

        private static Task CopyDirectoryTreeAsync(
            GuestVolumeFiles volume,
            string sourceDirectory,
            string destinationDirectory,
            bool readOnly = false,
            Action<string>? log = null) =>
            Task.Run(() =>
            {
                string sourceRoot = Path.GetFullPath(sourceDirectory);
                string destinationRoot = Path.GetFullPath(destinationDirectory);
                var rootInfo = new DirectoryInfo(sourceRoot);
                if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new GuestVolumeBoundaryException(SR.Gpu_HostReparseSourceCopyRefused(sourceRoot));
                }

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
                        pendingDirs.Push((subDir, Path.Combine(currentDestination, info.Name)));
                    }
                }

                Parallel.ForEach(
                    filesToCopy,
                    new ParallelOptions { MaxDegreeOfParallelism = 32 },
                    pair =>
                    {
                        try
                        {
                            volume.CopyFile(pair.Source, pair.Destination, readOnly, preserveTimestamps: readOnly);
                        }
                        catch (Exception ex) when (
                            GpuDriverStoreUpdate.IsEphemeralHostDriverStoreFile(pair.Source) &&
                            GpuDriverStoreUpdate.IsHostFileContention(ex))
                        {
                            try { volume.DeleteFileIfExists(pair.Destination); } catch { }
                            string relative = Path.GetRelativePath(sourceRoot, pair.Source);
                            log?.Invoke($"[GPU DriverStore] Skipped host-locked runtime file: {relative}");
                        }
                    });
            });

        private async Task RunGpuQuotaCooperativeStepAsync(
            Guid vmId,
            GuestVolumeFiles volume,
            IReadOnlyList<HostGpuInfo> gpus,
            IReadOnlyList<GpuDriverPackagePlan> packagePlans,
            GpuDriverStoreUpdate update,
            GpuQuotaFlow quotaFlow,
            IReadOnlyList<GpuQuotaItem>? requestedQuotas,
            GpuQuotaExtensionCoordinator? coordinator,
            Action<string> log)
        {
            var adapters = new List<GpuQuotaTargetAdapter>();
            for (int i = 0; i < packagePlans.Count; i++)
            {
                var plan = packagePlans[i];
                if (plan.IsComputeAccelerator) continue;
                string deviceRef = !string.IsNullOrWhiteSpace(plan.HostInstanceId)
                    ? plan.HostInstanceId!
                    : (i < gpus.Count ? (string.IsNullOrWhiteSpace(gpus[i].InstanceId) ? gpus[i].PartitionableGpuPath : gpus[i].InstanceId) : string.Empty);
                string vendor = plan.Vendor switch
                {
                    GpuDriverVendor.Nvidia => "nvidia",
                    GpuDriverVendor.Intel => "intel",
                    GpuDriverVendor.Amd => "amd",
                    GpuDriverVendor.Qualcomm => "qualcomm",
                    _ => "unknown"
                };
                string driverVersion = i < gpus.Count ? (gpus[i].DriverVersion ?? string.Empty) : string.Empty;
                var packages = update.GetPackagesForDevice(plan.HostInstanceId);
                adapters.Add(new GpuQuotaTargetAdapter(deviceRef, vendor, driverVersion, packages));
            }
            if (adapters.Count == 0) return;

            var request = new GpuQuotaRequest(
                Guid.NewGuid().ToString("N"),
                vmId,
                quotaFlow,
                adapters,
                requestedQuotas ?? []);

            var result = await (coordinator ?? new GpuQuotaExtensionCoordinator())
                .ExecuteWindowsDriverStepAsync(volume, request)
                .ConfigureAwait(false);
            LastGpuQuotaResult = result;

            switch (result.Outcome)
            {
                case GpuQuotaOutcome.None:
                    return;
                case GpuQuotaOutcome.Completed:
                    log($"[GPU Quota] Applied ({result.DeployedCount} entries, verified={result.VerifiedSha256})");
                    return;
                case GpuQuotaOutcome.Skipped:
                    log($"[GPU Quota] Skipped ({result.Authorization}): {result.Message}");
                    if (quotaFlow == GpuQuotaFlow.Update && result.PreviousQuotaDetected)
                    {
                        log($"[GPU Quota Warning] Existing GPU quota could not be confirmed during driver update ({result.DiagnosticId ?? "EXT-LIC-DENIED"})");
                    }
                    return;
                case GpuQuotaOutcome.Unconfirmed:
                    log($"[GPU Quota Warning] Authorization unconfirmed ({result.DiagnosticId ?? "EXT-LIC-UNKNOWN"}): {result.Message}");
                    return;
                case GpuQuotaOutcome.Blocked:
                    log($"[GPU Quota Warning] Provider blocked ({result.DiagnosticId ?? ExtensionSlotDiscovery.InvalidDiagnostic}): {result.Message}");
                    return;
                case GpuQuotaOutcome.Failed:
                    log($"[GPU Quota Warning] Quota deployment failed ({result.DiagnosticId ?? "EXT-APPLY-01"}): {result.Message}");
                    return;
                case GpuQuotaOutcome.Unknown:
                    throw new OperationOutcomeUnknownException(ApiResponse.Fail(
                        $"[GPU Quota] Outcome unknown ({result.DiagnosticId ?? "EXT-IO-LOST"}): {result.Message}",
                        kind: ApiErrorKind.OutcomeUnknown));
            }
        }

        private async Task RunGpuCountersCooperativeStepAsync(
            Guid vmId,
            GuestVolumeFiles volume,
            GpuCountersExtensionCoordinator? coordinator,
            Action<string> log)
        {
            try
            {
                var request = new GpuCountersRequest(
                    Guid.NewGuid().ToString("N"),
                    vmId,
                    Action: "apply");

                var result = await (coordinator ?? new GpuCountersExtensionCoordinator())
                    .ExecuteWindowsDriverStepAsync(volume, request)
                    .ConfigureAwait(false);
                LastGpuCountersResult = result;

                switch (result.Outcome)
                {
                    case GpuCountersOutcome.None:
                        return;
                    case GpuCountersOutcome.Completed:
                        log($"[Legacy GPU Metrics] Applied ({result.GuestArch}, build {result.GuestBuild})");
                        return;
                    case GpuCountersOutcome.Skipped:
                        log($"[Legacy GPU Metrics] Skipped: {result.Message}");
                        return;
                    case GpuCountersOutcome.Blocked:
                        log($"[Legacy GPU Metrics Warning] Provider blocked ({result.DiagnosticId ?? ExtensionSlotDiscovery.InvalidDiagnostic}): {result.Message}");
                        return;
                    default:
                        log($"[Legacy GPU Metrics Warning] Cooperative deployment did not complete ({result.DiagnosticId ?? "EXT-APPLY-01"}): {result.Message}");
                        return;
                }
            }
            catch (Exception ex)
            {
                // Cooperative metrics deployment must never block base GPU-PV driver injection.
                log($"[Legacy GPU Metrics Warning] Cooperative deployment exception: {ex.Message}");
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
        #endregion
    }
}
