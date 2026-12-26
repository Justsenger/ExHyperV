using System.Diagnostics;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services
{
    public static partial class VmPowerService
    {
        internal sealed record GpuSaveBackend(
            Func<Task<ApiResponse>> SaveDirect,
            Func<Task<ApiResponse<IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition>>>> CapturePartitions,
            Func<IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition>, Task<ApiResponse>> DetachPartitions,
            Func<IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition>, bool, Task<ApiResponse>> ReattachPartitions,
            Func<Task<ApiResponse<IReadOnlyList<VmGpuPartitionHotSwap.SavedGpuPartitionRecord>>>> ReadSavedMetadata,
            Func<IReadOnlyList<VmGpuPartitionHotSwap.SavedGpuPartitionRecord>, Task<ApiResponse>> WriteSavedMetadata,
            Func<Task<ApiResponse>> ClearSavedMetadata,
            Func<Func<Task<ApiResponse>>, Task<ApiResponse>> WithWriteLock,
            Func<Func<Task<ApiResponse>>, Task<ApiResponse>> WithPowerGate);

        private static GpuSaveBackend CreateGpuSaveBackend(Guid vmId, Func<Task<ApiResponse>> saveDirect) => new(
            saveDirect,
            () => VmGpuPartitionHotSwap.CaptureAllAsync(vmId),
            VmGpuPartitionHotSwap.DetachCapturedAsync,
            (partitions, skipIfAlreadyAttached) => VmGpuPartitionHotSwap.ReattachAllAsync(vmId, partitions, skipIfAlreadyAttached),
            () => VmMetadataService.ReadSavedGpuPartitionsAsync(vmId),
            records => VmMetadataService.WriteSavedGpuPartitionsUnderLockAsync(vmId, records),
            () => VmMetadataService.ClearSavedGpuPartitionsUnderLockAsync(vmId),
            action => HostResourceLock.IsHeld(VmSettingsWriteLock.Resource(vmId))
                ? action()
                : VmSettingsWriteLock.RunAsync(vmId, action),
            action => RunWithPowerGateAsync(vmId, action));

        internal static bool IsGpuSaveUnsupported(ApiResponse response) =>
            !response.Success && (response.DiagnosticCode == CoreErrorCode.Unsupported || response.ErrorKind == ApiErrorKind.Unsupported);

        /// <summary>执行保存状态；若命中 Hyper-V GPU-PV 不支持保存限制，按 VmSettingsWriteLock -> VmPowerGate 顺序持久化分区规格、热摘除并重试保存。</summary>
        internal static async Task<ApiResponse> ExecuteSaveWithGpuHotSwapAsync(Guid vmId, GpuSaveBackend backend)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId);
            var initial = await backend.WithPowerGate(backend.SaveDirect).ConfigureAwait(false);
            if (initial.Success || !IsGpuSaveUnsupported(initial))
                return initial;

            // 先释放 VmPowerGate，再按与 VmCheckpointService 一致的锁序（VmSettingsWriteLock -> VmPowerGate）重入。
            return await backend.WithWriteLock(() => backend.WithPowerGate(async () =>
            {
                var steps = new List<OperationStepResult>();
                var captured = await backend.CapturePartitions().ConfigureAwait(false);
                if (!captured.HasData)
                    return captured.Success ? initial : ApiResponse.FromFailure(captured);
                if (captured.Data!.Count == 0)
                    return initial;

                var partitions = captured.Data;
                var records = VmGpuPartitionHotSwap.ToSavedRecords(partitions);

                // 先把分区配置与 12 项配额写入 .vmcx，再执行热摘除，避免中途异常或崩溃丢失 GPU 配置。
                var persisted = await backend.WriteSavedMetadata(records).ConfigureAwait(false);
                steps.Add(OperationStepResult.From("PersistSavedGpuPartitions", persisted));
                if (!persisted.Success)
                {
                    return ApiResponse.Fail(
                        SR.Power_SavePersistGpuFailed + persisted.Error,
                        persisted.Code,
                        persisted.ErrorSource,
                        persisted.Exception,
                        persisted.ErrorKind).WithSteps(steps);
                }

                var detached = await backend.DetachPartitions(partitions).ConfigureAwait(false);
                steps.Add(OperationStepResult.From("DetachGpuPartitions", detached));
                if (!detached.Success)
                {
                    if (detached.ErrorKind != ApiErrorKind.OutcomeUnknown)
                        await TryClearSavedMetadataBestEffortAsync(vmId, backend, "SaveDetachRollbackClearFailed").ConfigureAwait(false);
                    return detached.WithSteps(steps);
                }

                var saved = await backend.SaveDirect().ConfigureAwait(false);
                steps.Add(OperationStepResult.From("Save", saved));
                if (saved.Success)
                {
                    CoreDiagnostics.Report("PowerSaveGpuDetached", TraceEventType.Information,
                        details: $"count={partitions.Count}", vmId: vmId);
                    return ApiResponse.Ok().WithSteps(steps);
                }

                if (saved.ErrorKind == ApiErrorKind.OutcomeUnknown)
                    return saved.WithSteps(steps);

                // 保存失败时立即热挂回 GPU 分区；挂回成功后清除暂存记录，失败则保留记录等待后续恢复。
                var reattached = await backend.ReattachPartitions(partitions, false).ConfigureAwait(false);
                steps.Add(OperationStepResult.From("ReattachGpuPartitions", reattached));
                if (reattached.Success)
                {
                    await TryClearSavedMetadataBestEffortAsync(vmId, backend, "SaveRollbackClearFailed").ConfigureAwait(false);
                    return saved.WithSteps(steps);
                }

                var kind = reattached.ErrorKind == ApiErrorKind.OutcomeUnknown
                    ? ApiErrorKind.OutcomeUnknown
                    : ApiErrorKind.CleanupRequired;
                return ApiResponse.Fail(
                    SR.Power_SaveAndRemountGpuFailed(saved.Error, reattached.Error),
                    reattached.Code,
                    reattached.ErrorSource,
                    reattached.Exception,
                    kind).WithSteps(steps);
            })).ConfigureAwait(false);
        }

        /// <summary>在 Start / TurnOff / Restart 成功后，如 .vmcx 中存有保存前暂存的 GPU-PV 分区记录，则自动热挂回并清理记录。</summary>
        internal static async Task<ApiResponse> RestoreSavedGpuPartitionsIfAnyAsync(
            Guid vmId,
            VmPowerAction action,
            GpuSaveBackend backend)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId);
            var peek = await backend.ReadSavedMetadata().ConfigureAwait(false);
            if (!peek.HasData)
            {
                if (peek.ErrorKind == ApiErrorKind.CleanupRequired)
                    return ApiResponse.FromFailure(peek);
                if (!peek.Success)
                {
                    CoreDiagnostics.Report("SavedGpuMetadataPeekFailed", TraceEventType.Warning,
                        vmId: vmId, errorKind: peek.ErrorKind, errorSource: peek.ErrorSource,
                        errorCode: peek.Code, diagnostic: peek.DiagnosticCode);
                }
                return ApiResponse.Ok();
            }

            if (peek.Data!.Count == 0)
                return ApiResponse.Ok();

            return await backend.WithWriteLock(async () =>
            {
                var steps = new List<OperationStepResult>();
                var current = await backend.ReadSavedMetadata().ConfigureAwait(false);
                if (!current.HasData)
                {
                    return ApiResponse.Fail(
                        GetRemountFailurePrefix(action) + current.Error,
                        current.Code,
                        current.ErrorSource,
                        current.Exception,
                        ApiErrorKind.CleanupRequired).WithSteps(steps);
                }

                if (current.Data!.Count == 0)
                    return ApiResponse.Ok();

                var partitions = VmGpuPartitionHotSwap.FromSavedRecords(current.Data);
                var reattached = await backend.ReattachPartitions(partitions, true).ConfigureAwait(false);
                steps.Add(OperationStepResult.From("ReattachGpuPartitions", reattached));
                if (!reattached.Success)
                {
                    var kind = reattached.ErrorKind == ApiErrorKind.OutcomeUnknown
                        ? ApiErrorKind.OutcomeUnknown
                        : ApiErrorKind.CleanupRequired;
                    return ApiResponse.Fail(
                        GetRemountFailurePrefix(action) + reattached.Error,
                        reattached.Code,
                        reattached.ErrorSource,
                        reattached.Exception,
                        kind).WithSteps(steps);
                }

                var cleared = await backend.ClearSavedMetadata().ConfigureAwait(false);
                steps.Add(OperationStepResult.From("ClearSavedGpuPartitions", cleared));
                if (!cleared.Success)
                {
                    CoreDiagnostics.Report("SavedGpuMetadataClearFailed", TraceEventType.Warning,
                        vmId: vmId, errorKind: cleared.ErrorKind, errorSource: cleared.ErrorSource,
                        errorCode: cleared.Code, diagnostic: cleared.DiagnosticCode);
                }

                CoreDiagnostics.Report("PowerRestoreGpuReattached", TraceEventType.Information,
                    details: $"action={action} count={partitions.Length}", vmId: vmId);
                return ApiResponse.Ok().WithSteps(steps);
            }).ConfigureAwait(false);
        }

        private static string GetRemountFailurePrefix(VmPowerAction action) => action switch
        {
            VmPowerAction.TurnOff => SR.Power_TurnOffRemountGpuFailed,
            VmPowerAction.Restart => SR.Power_RestartRemountGpuFailed,
            _ => SR.Power_ResumedRemountGpuFailed
        };

        private static async Task TryClearSavedMetadataBestEffortAsync(Guid vmId, GpuSaveBackend backend, string eventName)
        {
            try
            {
                var cleared = await backend.ClearSavedMetadata().ConfigureAwait(false);
                if (!cleared.Success)
                    CoreDiagnostics.Report(eventName, TraceEventType.Warning, vmId: vmId, errorKind: cleared.ErrorKind, errorSource: cleared.ErrorSource,
                        errorCode: cleared.Code, diagnostic: cleared.DiagnosticCode);
            }
            catch (Exception ex)
            {
                CoreDiagnostics.Report(eventName, TraceEventType.Warning, error: ex, vmId: vmId);
            }
        }
    }
}
