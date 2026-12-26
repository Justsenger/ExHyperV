using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using ExHyperV.Models;
using ExHyperV.Tools;
using ExHyperV.Vmcx;

namespace ExHyperV.Services;

/// <summary>
/// 注册虚拟机的离线 .vmcx 局部设置协调器。
/// 统一收口单机写锁（VmSettingsWriteLock）、关机状态双重校验，以及“先执行 WMI 前置写入，再提交 .vmcx 隐藏键值补丁”的固定事务顺序，
/// 防止同一保存批次内 WMI 回写覆盖刚写入的 .vmcx 隐藏字段。
/// </summary>
internal static class VmVmcxSettingsPatcher
{
    internal sealed record VmResolvedVmcxTarget(
        Guid VmId,
        string FilePath,
        VmState State,
        string? VmVersion,
        int Generation);

    internal static async Task<ApiResponse<VmResolvedVmcxTarget>> ResolveTargetAsync(Guid vmId)
    {
        if (vmId == Guid.Empty)
            return ApiResponse<VmResolvedVmcxTarget>.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);

        var config = await WmiApi.QueryFirstAsync(
            $"SELECT ConfigurationDataRoot, ConfigurationFile, Version, VirtualSystemSubType FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
            obj => (
                Root: obj["ConfigurationDataRoot"]?.ToString(),
                File: obj["ConfigurationFile"]?.ToString(),
                Version: obj["Version"]?.ToString(),
                SubType: obj["VirtualSystemSubType"]?.ToString())).ConfigureAwait(false);

        if (!config.HasData)
        {
            return ApiResponse<VmResolvedVmcxTarget>.Fail(
                config.Success ? SR.GpuRepair_VmcxNotFound : config.Error,
                config.Code,
                config.ErrorSource,
                config.Exception,
                config.Success ? ApiErrorKind.NotFound : config.ErrorKind);
        }

        var state = await WmiApi.QueryFirstAsync(
            $"SELECT EnabledState FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(vmId)}",
            obj => Convert.ToUInt16(obj["EnabledState"] ?? 0)).ConfigureAwait(false);

        if (!state.HasData)
        {
            return ApiResponse<VmResolvedVmcxTarget>.Fail(
                state.Success ? SR.Gpu_VmNotFound : state.Error,
                state.Code,
                state.ErrorSource,
                state.Exception,
                state.Success ? ApiErrorKind.NotFound : state.ErrorKind);
        }

        try
        {
            string path = VmConfigurationPaths.Resolve(config.Data.File ?? string.Empty, config.Data.Root);
            if (!File.Exists(path))
                return ApiResponse<VmResolvedVmcxTarget>.Fail(SR.GpuRepair_VmcxNotFound, kind: ApiErrorKind.NotFound);

            int generation = ParseGeneration(config.Data.SubType);
            return ApiResponse<VmResolvedVmcxTarget>.Ok(
                new(vmId, path, VmMapper.MapState(state.Data), config.Data.Version, generation));
        }
        catch (Exception error)
        {
            return ApiResponse<VmResolvedVmcxTarget>.Fail(error.Message, exception: error, kind: ApiErrorKind.OperationFailed);
        }
    }

    internal static Task<ApiResponse<VmcxEditResult>> ApplyOfflinePatchesAsync(
        Guid vmId,
        IReadOnlyList<VmcxKeyPatch> patches,
        Func<Task<ApiResponse>>? wmiPrerequisiteStep = null,
        bool deleteBackupOnSuccess = true)
        => ExecuteOrderedOfflineTransactionAsync(
            vmId,
            patches,
            ResolveTargetAsync,
            (filePath, items) => Task.Run(() => VmcxStore.PatchValuesInPlace(filePath, items)),
            wmiPrerequisiteStep,
            deleteBackupOnSuccess);

    internal static async Task<ApiResponse<VmcxEditResult>> ExecuteOrderedOfflineTransactionAsync(
        Guid vmId,
        IReadOnlyList<VmcxKeyPatch> patches,
        Func<Guid, Task<ApiResponse<VmResolvedVmcxTarget>>> resolveTargetAsync,
        Func<string, IReadOnlyList<VmcxKeyPatch>, Task<VmcxEditResult>> applyFilePatchAsync,
        Func<Task<ApiResponse>>? wmiPrerequisiteStep = null,
        bool deleteBackupOnSuccess = true)
    {
        if (vmId == Guid.Empty)
            return ApiResponse<VmcxEditResult>.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
        if (patches is null)
            return ApiResponse<VmcxEditResult>.Fail("VMCX patch list is required.", kind: ApiErrorKind.InvalidArgument);
        ArgumentNullException.ThrowIfNull(resolveTargetAsync);
        ArgumentNullException.ThrowIfNull(applyFilePatchAsync);

        return await VmSettingsWriteLock.RunAsync(vmId, async () =>
        {
            var initial = await resolveTargetAsync(vmId).ConfigureAwait(false);
            if (!initial.HasData)
                return ApiResponse<VmcxEditResult>.FromFailure(initial);

            var powerCheck = VmModificationCondition.PoweredOff(initial.Data.State);
            if (!powerCheck.CanModify)
                return ApiResponse<VmcxEditResult>.Fail(powerCheck.Reason, kind: powerCheck.ErrorKind);

            // 铁律：同一保存事务同时含 WMI 与 .vmcx 字段时，必须先完成 WMI 提交，再在关机复核后补写 .vmcx 隐藏字段。
            if (wmiPrerequisiteStep is not null)
            {
                var wmiOutcome = await wmiPrerequisiteStep().ConfigureAwait(false);
                if (!wmiOutcome.Success)
                {
                    return ApiResponse<VmcxEditResult>.Fail(
                        wmiOutcome.Error,
                        wmiOutcome.Code,
                        wmiOutcome.ErrorSource,
                        wmiOutcome.Exception,
                        wmiOutcome.ErrorKind);
                }
            }

            var confirmed = await resolveTargetAsync(vmId).ConfigureAwait(false);
            if (!confirmed.HasData)
                return ApiResponse<VmcxEditResult>.FromFailure(confirmed);
            if (confirmed.Data.State != VmState.PoweredOff
                || !string.Equals(confirmed.Data.FilePath, initial.Data.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                return ApiResponse<VmcxEditResult>.Fail(SR.Gpu_RepairVmStateChangedRescan, kind: ApiErrorKind.Conflict);
            }

            try
            {
                var editResult = await applyFilePatchAsync(confirmed.Data.FilePath, patches).ConfigureAwait(false);
                if (deleteBackupOnSuccess && !string.IsNullOrEmpty(editResult.BackupPath))
                {
                    try
                    {
                        if (File.Exists(editResult.BackupPath))
                            File.Delete(editResult.BackupPath);
                    }
                    catch (Exception cleanupError)
                    {
                        CoreDiagnostics.Report("VmcxPatchBackupCleanupFailed", vmId: vmId, error: cleanupError);
                    }
                }
                return ApiResponse<VmcxEditResult>.Ok(editResult);
            }
            catch (VmcxEditException editError)
            {
                string detail = editError.Message;
                if (!string.IsNullOrEmpty(editError.BackupPath))
                    detail += SR.Gpu_BackupLabel + editError.BackupPath;
                return ApiResponse<VmcxEditResult>.Fail(
                    detail,
                    exception: editError,
                    kind: editError.OriginalIntact ? ApiErrorKind.OperationFailed : ApiErrorKind.CleanupRequired);
            }
            catch (Exception error)
            {
                return ApiResponse<VmcxEditResult>.Fail(error.Message, exception: error, kind: ApiErrorKind.OperationFailed);
            }
        }).ConfigureAwait(false);
    }

    internal static int ParseGeneration(string? subType)
    {
        if (string.IsNullOrWhiteSpace(subType)) return 0;
        if (subType.EndsWith(":2", StringComparison.Ordinal)) return 2;
        if (subType.EndsWith(":1", StringComparison.Ordinal)) return 1;
        return 0;
    }
}
