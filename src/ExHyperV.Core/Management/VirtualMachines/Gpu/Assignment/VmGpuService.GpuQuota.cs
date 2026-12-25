using System.Diagnostics;
using System.IO;
using ExHyperV.Extensions;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services
{
    public partial class VmGpuService
    {
        internal async Task<ApiResponse<GpuQuotaExecutionResult>> ExecuteStandaloneGpuQuotaByPartitionIdAsync(
            Guid vmId,
            string? partitionGuidOrNumber,
            IReadOnlyList<GpuQuotaItem> quotas,
            string action = "apply",
            Action<string>? progressCallback = null,
            GpuQuotaExtensionCoordinator? quotaCoordinator = null,
            CancellationToken cancellationToken = default)
        {
            if (vmId == Guid.Empty)
                return ApiResponse<GpuQuotaExecutionResult>.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);

            var scan = await ScanVmPartitionsAsync(vmId, cancellationToken).ConfigureAwait(false);
            if (scan.OutcomeUnknown)
                return ApiResponse<GpuQuotaExecutionResult>.Fail(string.Join(Environment.NewLine, scan.Errors.Concat(scan.CleanupErrors)), kind: ApiErrorKind.OutcomeUnknown);
            if (scan.CleanupRequired)
                return ApiResponse<GpuQuotaExecutionResult>.Fail(string.Join(Environment.NewLine, scan.Errors.Concat(scan.CleanupErrors)), kind: ApiErrorKind.CleanupRequired);
            if (!scan.Success)
                return ApiResponse<GpuQuotaExecutionResult>.Fail(string.Join(Environment.NewLine, scan.Errors), kind: ApiErrorKind.OperationFailed);

            var windowsPartitions = scan.Partitions
                .Where(p => p.OsType == OperatingSystemType.Windows && !p.IsBitLocker)
                .ToArray();
            if (windowsPartitions.Length == 0)
            {
                bool hasBitLocker = scan.Partitions.Any(p => p.IsBitLocker);
                return ApiResponse<GpuQuotaExecutionResult>.Fail(
                    hasBitLocker ? Properties.Resources.Error_Gpu_BitLocker : Properties.Resources.Gpu_InvalidPartition,
                    kind: ApiErrorKind.InvalidState);
            }

            var (selected, errorKind) = SelectStandaloneWindowsPartition(windowsPartitions, partitionGuidOrNumber);
            if (selected == null)
                return ApiResponse<GpuQuotaExecutionResult>.Fail(Properties.Resources.Gpu_InvalidPartition, kind: errorKind);

            return await ExecuteStandaloneGpuQuotaAsync(
                vmId, selected, quotas, action, progressCallback, quotaCoordinator, cancellationToken).ConfigureAwait(false);
        }

        internal static (DiskPartitionInfo? Partition, ApiErrorKind ErrorKind) SelectStandaloneWindowsPartition(
            IReadOnlyList<DiskPartitionInfo> windowsPartitions, string? partitionGuidOrNumber)
        {
            if (windowsPartitions.Count == 0)
                return (null, ApiErrorKind.InvalidState);

            if (string.IsNullOrWhiteSpace(partitionGuidOrNumber))
            {
                return windowsPartitions.Count == 1
                    ? (windowsPartitions[0], ApiErrorKind.None)
                    : (null, ApiErrorKind.Conflict);
            }

            string selector = partitionGuidOrNumber.Trim();
            DiskPartitionInfo[] matches = Guid.TryParse(selector, out var targetGuid) && targetGuid != Guid.Empty
                ? windowsPartitions.Where(p => p.PartitionGuid == targetGuid).ToArray()
                : windowsPartitions.Where(p => string.Equals(
                    p.PartitionNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    selector,
                    StringComparison.OrdinalIgnoreCase)).ToArray();

            if (matches.Length == 0) return (null, ApiErrorKind.InvalidArgument);
            if (matches.Length > 1) return (null, ApiErrorKind.Conflict);
            return (matches[0], ApiErrorKind.None);
        }

        // Core owns the entire disk lock, mount, partition identity check, and unmount cleanup lease.
        // The trusted gpu-quota extension only executes within this mounted window without reinstalling drivers.
        internal async Task<ApiResponse<GpuQuotaExecutionResult>> ExecuteStandaloneGpuQuotaAsync(
            Guid vmId,
            DiskPartitionInfo selectedPartition,
            IReadOnlyList<GpuQuotaItem> quotas,
            string action = "apply",
            Action<string>? progressCallback = null,
            GpuQuotaExtensionCoordinator? quotaCoordinator = null,
            CancellationToken cancellationToken = default)
        {
            if (vmId == Guid.Empty)
                return ApiResponse<GpuQuotaExecutionResult>.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
            if (selectedPartition == null)
                return ApiResponse<GpuQuotaExecutionResult>.Fail(Properties.Resources.Error_Common_NoPartitionSelected, kind: ApiErrorKind.InvalidArgument);

            string normalizedAction = (action ?? "apply").Trim().ToLowerInvariant();
            if (normalizedAction is not ("apply" or "remove"))
                return ApiResponse<GpuQuotaExecutionResult>.Fail("Unsupported quota action.", kind: ApiErrorKind.InvalidArgument);
            if (normalizedAction == "apply" && (quotas == null || quotas.Count == 0))
                return ApiResponse<GpuQuotaExecutionResult>.Fail("At least one GPU quota entry is required.", kind: ApiErrorKind.InvalidArgument);

            if (selectedPartition.ScannedVmId != vmId ||
                selectedPartition.ScannedDiskPath != selectedPartition.DiskPath ||
                selectedPartition.ScannedPhysical != selectedPartition.IsPhysicalDisk)
                return ApiResponse<GpuQuotaExecutionResult>.Fail(SR.Gpu_PartitionNotFromOriginalScan, kind: ApiErrorKind.Conflict);

            var state = await VmConfigurationState.ReadAsync(vmId).ConfigureAwait(false);
            if (!state.HasData || !state.Data!.IsPoweredOff)
                return ApiResponse<GpuQuotaExecutionResult>.Fail(SR.Gpu_VmMustBeOff, kind: ApiErrorKind.InvalidState);

            var storage = await VmStorageService.GetVmStorageItemsAsync(vmId).ConfigureAwait(false);
            if (!storage.HasData)
                return ApiResponse<GpuQuotaExecutionResult>.Fail(storage.Error, storage.Code, storage.ErrorSource, storage.Exception, storage.ErrorKind);
            if (!storage.Data!.Any(item => item.DriveType == "HardDisk" &&
                (item.DiskType == "Physical") == selectedPartition.IsPhysicalDisk &&
                (selectedPartition.IsPhysicalDisk
                    ? int.TryParse(selectedPartition.DiskPath, out int diskNumber) && item.DiskNumber == diskNumber
                    : string.Equals(item.PathOrDiskNumber, selectedPartition.DiskPath, StringComparison.OrdinalIgnoreCase))))
                return ApiResponse<GpuQuotaExecutionResult>.Fail(SR.Gpu_ScannedDiskNotOwnedByTargetVm, kind: ApiErrorKind.Conflict);

            var diskTarget = new VmDiskTarget
            {
                IsPhysical = selectedPartition.IsPhysicalDisk,
                Path = selectedPartition.IsPhysicalDisk ? string.Empty : selectedPartition.DiskPath,
                PhysicalDiskNumber = selectedPartition.IsPhysicalDisk ? int.Parse(selectedPartition.DiskPath) : 0
            };

            try
            {
                if (diskTarget.IsPhysical)
                {
                    return await HostDiskService.WithDiskLockAsync(diskTarget.PhysicalDiskNumber, async () =>
                    {
                        await VerifyDiskTargetAsync(vmId, diskTarget).ConfigureAwait(false);
                        return await ExecuteStandaloneGpuQuotaUnderMountAsync(
                            vmId, diskTarget, selectedPartition, -1, quotas ?? [], normalizedAction,
                            progressCallback, quotaCoordinator, cancellationToken).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                }

                var cleanup = new List<ApiResponse>();
                ApiResponse<GpuQuotaExecutionResult> result;
                try
                {
                    result = await WithTemporaryImageAsync(vmId, diskTarget, false,
                        number => ExecuteStandaloneGpuQuotaUnderMountAsync(
                            vmId, diskTarget, selectedPartition, number, quotas ?? [], normalizedAction,
                            progressCallback, quotaCoordinator, cancellationToken),
                        cleanup.Add).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    if (error is OperationOutcomeUnknownException || cleanup.Any(item => item.ErrorKind == ApiErrorKind.OutcomeUnknown))
                    {
                        return ApiResponse<GpuQuotaExecutionResult>.Fail(
                            string.Join(Environment.NewLine, new[] { error.Message }.Concat(cleanup.Select(item => item.Error))),
                            exception: error, kind: ApiErrorKind.OutcomeUnknown);
                    }
                    if (cleanup.Count > 0)
                    {
                        return ApiResponse<GpuQuotaExecutionResult>.Fail(
                            string.Join(Environment.NewLine, new[] { error.Message }.Concat(cleanup.Select(item => item.Error))),
                            exception: error, kind: ApiErrorKind.CleanupRequired);
                    }
                    throw;
                }

                if (cleanup.Any(item => item.ErrorKind == ApiErrorKind.OutcomeUnknown))
                {
                    return ApiResponse<GpuQuotaExecutionResult>.Fail(
                        string.Join(Environment.NewLine, (result.Success ? Enumerable.Empty<string>() : new[] { result.Error }).Concat(cleanup.Select(item => item.Error))),
                        kind: ApiErrorKind.OutcomeUnknown);
                }
                if (cleanup.Count > 0)
                {
                    return ApiResponse<GpuQuotaExecutionResult>.Fail(
                        string.Join(Environment.NewLine, (result.Success ? Enumerable.Empty<string>() : new[] { result.Error }).Concat(cleanup.Select(item => item.Error))),
                        kind: ApiErrorKind.CleanupRequired);
                }
                return result;
            }
            catch (OperationOutcomeUnknownException ex)
            {
                return ApiResponse<GpuQuotaExecutionResult>.Fail(ex.Result.Error, ex.Result.Code, ex.Result.ErrorSource, ex.Result.Exception, ApiErrorKind.OutcomeUnknown);
            }
            catch (WindowsSyncCleanupException ex)
            {
                return ApiResponse<GpuQuotaExecutionResult>.Fail(ex.Message, exception: ex, kind: ApiErrorKind.CleanupRequired);
            }
            catch (Exception ex)
            {
                bool needsCleanup = GpuRecoveryJournal.Current?.NeedsCleanup == true;
                return ApiResponse<GpuQuotaExecutionResult>.Fail(ex.Message, exception: ex,
                    kind: needsCleanup ? ApiErrorKind.CleanupRequired : ApiErrorKind.OperationFailed);
            }
        }

        private async Task<ApiResponse<GpuQuotaExecutionResult>> ExecuteStandaloneGpuQuotaUnderMountAsync(
            Guid vmId,
            VmDiskTarget diskTarget,
            DiskPartitionInfo partition,
            int mountedDiskNumber,
            IReadOnlyList<GpuQuotaItem> quotas,
            string action,
            Action<string>? progressCallback,
            GpuQuotaExtensionCoordinator? quotaCoordinator,
            CancellationToken cancellationToken)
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

            void Log(string msg) => progressCallback?.Invoke(msg);
            ApiResponse<GpuQuotaExecutionResult> Failure(string message, ApiErrorKind kind = ApiErrorKind.OperationFailed)
            {
                operationFailure = message;
                return ApiResponse<GpuQuotaExecutionResult>.Fail(message, kind: kind);
            }

            try
            {
                if (isPhysical)
                {
                    hostDiskNumber = diskTarget.PhysicalDiskNumber;
                    var before = await HostDiskService.ReadDiskSnapshotAsync(hostDiskNumber).ConfigureAwait(false);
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
                        }).ConfigureAwait(false);
                    OperationOutcomeUnknownException.ThrowIfUnknown(detachResult);
                    if (!detachResult.Success)
                        return Failure(string.IsNullOrWhiteSpace(detachResult.Error)
                            ? Properties.Resources.Error_Gpu_DiskNotFound
                            : detachResult.Error, detachResult.ErrorKind);
                    savedCtrlType = detachResult.Data!.ControllerType;
                    savedCtrlNum = detachResult.Data!.ControllerNumber;
                    savedCtrlLoc = detachResult.Data!.Location;
                    detachSuccess = true;

                    var online = await HostDiskService.SetDiskOfflineStatusCoreAsync(hostDiskNumber, false).ConfigureAwait(false);
                    OperationOutcomeUnknownException.ThrowIfUnknown(online);
                    if (!online.Success) return Failure(online.Error, online.ErrorKind);
                    var writable = await HostDiskService.SetDiskReadOnlyCoreAsync(hostDiskNumber, false).ConfigureAwait(false);
                    OperationOutcomeUnknownException.ThrowIfUnknown(writable);
                    if (!writable.Success) return Failure(writable.Error, writable.ErrorKind);
                }
                else
                {
                    hostDiskNumber = mountedDiskNumber;
                    if (partition.ScannedImageIdentity == null || partition.ScannedImageIdentity != HostDiskResource.Image(diskTarget.Path))
                        return Failure(SR.Gpu_ScannedDiskNotOwnedByTargetVm, ApiErrorKind.Conflict);
                }

                var mounted = await ReadMountedGpuPartitionsAsync(hostDiskNumber, cancellationToken).ConfigureAwait(false);
                if (mounted.Count(p => p.PartitionNumber == partition.PartitionNumber &&
                    p.PartitionGuid == partition.PartitionGuid && p.StartLba == partition.StartLba &&
                    p.SizeInBytes == partition.SizeInBytes && p.OsType == OperatingSystemType.Windows) != 1)
                    return Failure(Properties.Resources.Gpu_InvalidPartition, ApiErrorKind.Conflict);

                var (suggestedLetter, createdLetterRecovery, assignResult) =
                    await HostResourceLock.RunAsync(DriveLetterResourceKey, async () =>
                    {
                        char letter = GetFreeDriveLetter();
                        GpuRecoveryWork? recovery = await GpuDiskRecovery.DriveLetterAsync(
                            vmId, hostDiskNumber, partition.PartitionNumber, letter,
                            isPhysical ? null : diskTarget.Path).ConfigureAwait(false);
                        var assign = await HostDiskService.AssignPartitionDriveLetterCoreAsync(hostDiskNumber, partition.PartitionNumber, letter).ConfigureAwait(false);
                        return (letter, recovery, assign);
                    }).ConfigureAwait(false);
                letterRecovery = createdLetterRecovery;
                OperationOutcomeUnknownException.ThrowIfUnknown(assignResult);
                if (!assignResult.Success)
                {
                    letterRecovery?.Finish();
                    return Failure(string.IsNullOrWhiteSpace(assignResult.Error)
                        ? Properties.Resources.Error_Gpu_AssignDriveLetterFailed
                        : assignResult.Error);
                }
                assignedDriveLetter = $"{suggestedLetter}:\\";

                var volResp = await WmiApi.QueryFirstCimAsync(
                    $"SELECT * FROM MSFT_Volume WHERE DriveLetter = '{assignedDriveLetter[0]}'",
                    obj => obj["FileSystem"]?.ToString() ?? "",
                    WmiScope.Storage).ConfigureAwait(false);
                if (volResp.HasData && string.IsNullOrWhiteSpace(volResp.Data))
                    return Failure(Properties.Resources.Error_Gpu_BitLocker);

                var partitionPaths = await WmiApi.QueryCimAsync(
                    $"SELECT AccessPaths FROM MSFT_Partition WHERE DiskNumber={hostDiskNumber} AND PartitionNumber={partition.PartitionNumber}",
                    row => row["AccessPaths"] as string[] ?? [], WmiScope.Storage).ConfigureAwait(false);
                if (!partitionPaths.HasData || partitionPaths.Data.Count != 1)
                    throw new IOException(SR.Gpu_TargetPartitionVolumePathUnverified);

                string guestRoot = GuestVolumeFiles.PartitionVolume(partitionPaths.Data[0], suggestedLetter);
                using var volume = new GuestVolumeFiles(guestRoot);
                if (!Directory.Exists(Path.Combine(guestRoot, "Windows", "System32")))
                    return Failure(string.Format(Properties.Resources.Error_Gpu_InvalidSystemPart, guestRoot));

                var adapters = new List<GpuQuotaTargetAdapter>();
                var vmAdapters = await TryGetVmGpuAdaptersAsync(vmId).ConfigureAwait(false);
                if (vmAdapters.Success)
                {
                    foreach (var (_, instancePath) in vmAdapters.Adapters)
                    {
                        var vendorEnum = GpuDriverPackageResolver.ResolveVendor(instancePath, string.Empty, null, null);
                        string vendor = vendorEnum switch
                        {
                            GpuDriverVendor.Nvidia => "nvidia",
                            GpuDriverVendor.Intel => "intel",
                            GpuDriverVendor.Amd => "amd",
                            GpuDriverVendor.Qualcomm => "qualcomm",
                            _ => "unknown"
                        };
                        adapters.Add(new GpuQuotaTargetAdapter(instancePath, vendor, string.Empty, []));
                    }
                }

                var request = new GpuQuotaRequest(
                    Guid.NewGuid().ToString("N"),
                    vmId,
                    GpuQuotaFlow.Adjust,
                    adapters,
                    quotas,
                    Action: action);

                Log($"[GPU Quota] Executing standalone action={action} for VM {vmId:D}");
                var result = await (quotaCoordinator ?? new GpuQuotaExtensionCoordinator())
                    .ExecuteWindowsDriverStepAsync(volume, request, cancellationToken)
                    .ConfigureAwait(false);
                LastGpuQuotaResult = result;

                if (result.Outcome == GpuQuotaOutcome.Unknown)
                {
                    mutationUnknown = true;
                    throw new OperationOutcomeUnknownException(ApiResponse.Fail(
                        $"[GPU Quota] Outcome unknown ({result.DiagnosticId ?? "EXT-IO-LOST"}): {result.Message}",
                        kind: ApiErrorKind.OutcomeUnknown));
                }

                return ApiResponse<GpuQuotaExecutionResult>.Ok(result);
            }
            catch (OperationOutcomeUnknownException)
            {
                mutationUnknown = true;
                throw;
            }
            catch (Exception ex)
            {
                operationException = ex;
                CoreDiagnostics.Report("StandaloneGpuQuotaFailed", TraceEventType.Error, error: ex, vmId: vmId);
                return Failure(FormatDeploymentExceptionMessage(ex));
            }
            finally
            {
                var cleanupErrors = new List<string>();
                if (!mutationUnknown && !string.IsNullOrEmpty(assignedDriveLetter))
                {
                    try
                    {
                        bool sameDisk;
                        if (isPhysical)
                        {
                            var current = await HostDiskService.ReadDiskSnapshotAsync(hostDiskNumber).ConfigureAwait(false);
                            sameDisk = current.HasData && originalPhysicalDisk?.SameDevice(current.Data!) == true;
                        }
                        else
                        {
                            var image = await HostDiskService.ReadImageAsync(diskTarget.Path).ConfigureAwait(false);
                            sameDisk = image.HasData && image.Data!.Attached && image.Data.Number == hostDiskNumber;
                        }
                        if (!sameDisk) cleanupErrors.Add(SR.Gpu_TemporaryDriveDiskUnconfirmed);
                        else
                        {
                            var removed = await HostDiskService.RemovePartitionAccessPathCoreAsync(hostDiskNumber,
                                partition.PartitionNumber, assignedDriveLetter[0]).ConfigureAwait(false);
                            mutationUnknown |= removed.ErrorKind == ApiErrorKind.OutcomeUnknown;
                            if (!removed.Success) cleanupErrors.Add(SR.Gpu_TemporaryDriveLetterRemoveFailed + removed.Error);
                            else letterRecovery?.Finish();
                        }
                    }
                    catch (Exception ex) { cleanupErrors.Add(SR.Gpu_TemporaryDriveLetterRemoveFailed + ex.Message); }
                }

                if (!mutationUnknown && isPhysical && hostDiskNumber != -1 && detachSuccess)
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
                        }).ConfigureAwait(false);
                        mutationUnknown |= remountResult.ErrorKind == ApiErrorKind.OutcomeUnknown;
                        if (!remountResult.Success) cleanupErrors.Add(SR.Gpu_PhysicalDiskReattachFailed + remountResult.Error);
                    }
                    catch (Exception ex) { cleanupErrors.Add(SR.Gpu_PhysicalDiskReattachFailed + ex.Message); }
                    try
                    {
                        if (!mutationUnknown)
                        {
                            var restored = await HostDiskService.RestoreDiskCoreAsync(originalPhysicalDisk!).ConfigureAwait(false);
                            mutationUnknown |= restored.ErrorKind == ApiErrorKind.OutcomeUnknown;
                            if (!restored.Success) cleanupErrors.Add(restored.Error);
                        }
                    }
                    catch (Exception ex) { cleanupErrors.Add(SR.Gpu_PhysicalDiskRestoreFailed + ex.Message); }
                }

                if (cleanupErrors.Count > 0)
                {
                    if (mutationUnknown)
                    {
                        throw new OperationOutcomeUnknownException(ApiResponse.Fail(string.Join(Environment.NewLine,
                            (operationFailure == null ? Enumerable.Empty<string>() : new[] { operationFailure }).Concat(cleanupErrors)),
                            exception: operationException, kind: ApiErrorKind.OutcomeUnknown));
                    }
                    if (operationFailure != null) cleanupErrors.Insert(0, operationFailure);
                    throw new WindowsSyncCleanupException(string.Join(Environment.NewLine, cleanupErrors), operationException);
                }
            }
        }
    }
}
