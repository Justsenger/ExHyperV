using System.Management;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>解析和准备导入预览，再按选择实现虚拟机；会话负责暂存资源的释放。</summary>
public static partial class VmImportService
{
    /// <summary>将一个已准备的导入会话注册为虚拟机，按所选模式复制或重用配置和磁盘。</summary>
    /// <param name="session">由预览创建的单机会话；目录来源沿用预览解析的源磁盘路径，文件消失后返回失败，不改用其他同名磁盘。此方法按需解压和复制文件，不支持并发重复导入同一会话。</param>
    /// <param name="options">该虚拟机的导入选择，必须明确 GUID 策略；名称、目录及交换机映射未指定时沿用原规则。选项校验失败不会开始导入，可以修正选项后重试。</param>
    /// <param name="progress">可选进度接收器；null 时不通知。回调线程由具体 IProgress 实现决定。</param>
    /// <param name="cancellationToken">协作取消令牌；默认不请求取消。取消不撤销已完成的主机或文件修改。</param>
    /// <returns>虚拟机 GUID、注册结果、原生任务状态及清理结果。失败时可能已注册或留下资源，分别查看对应结果项。</returns>
    /// <remarks>进入最后的实现计划系统步骤后不再取消，返回实际实现结果；此前的原生写入先确认终态再响应取消。已导入的虚拟机予以保留，由调用者管理；会话释放清理工作资源，原生状态未确认时保留资源并报告。网络引用不存在时按导入规则断开相关连接。一旦开始执行导入，无论成功或失败，该会话都不再重新导入；重试需先清理并重新准备预览。</remarks>
    /// <exception cref="ObjectDisposedException">会话已请求释放，不能再次导入。</exception>
    /// <exception cref="InvalidOperationException">同一会话正用于其他导入或批次准备操作。</exception>
    /// <instanceentry label="导入虚拟机" category="导入" order="10">
    /// <step>调用 <c>PreparePreviewsAsync</c> 解析来源目录或 ZIP，取得导入批次并检查预览。使用 <c>await using</c> 管理返回批次。</step>
    /// <step>ZIP 需要密码、解压额度或指定预览工作目录时，在准备入口传入 <c>VmImportArchiveOptions</c>；这些参数及累计额度会沿用到后续导入，不在 ImportAsync 重新设置。</step>
    /// <step>检查预览并创建 <c>VmImportOptions</c>，明确 Preserve 或 GenerateNew；按需填写名称、完整目标目录和源交换机 GUID 映射。预览不用于修改选项。</step>
    /// <step>从 <c>batch.VirtualMachines</c> 选择一个会话，调用 <c>ImportAsync(session, options)</c>；查看结果中的 GUID、注册状态和清理信息。方法会自行校验来源、目标和网络；释放批次只清理工作资源，不删除已导入虚拟机。</step>
    /// </instanceentry>
    public static async Task<VmImportResult> ImportAsync(
        VmImportSession session,
        VmImportOptions options,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var operation = session.Lifetime.Enter(cancellationToken);
        return await ImportSessionCoreAsync(session, options, progress, operation.Token);
    }

    private static async Task<VmImportResult> ImportSessionCoreAsync(
        VmImportSession session, VmImportOptions options, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        RefreshRetainedImportPaths(session);
        if (session.IsRealized)
            return GetImportResult(session, false, SR.VmImport_SessionAlreadySucceeded);
        if (session.OperationStateUnknown)
            return GetImportResult(session, false, SR.VmImport_PreviousNativeOperationUnconfirmed) with
            {
                Failure = new(ApiErrorKind.OutcomeUnknown, -1, ApiErrorSource.None, SR.VmImport_PreviousNativeOperationUnconfirmed)
            };
        if (!string.IsNullOrWhiteSpace(session.PlannedSystemPath)
            || session.CleanupState is VmImportCleanupState.Failed or VmImportCleanupState.Deferred)
            return GetImportResult(session, false, SR.VmImport_PreviousCleanupPending);
        if (session.ImportStarted)
            return GetImportResult(session, false, SR.VmImport_SessionAlreadyExecuted);
        if (GetPreviewError([session.Preview]) is string previewError)
            return GetImportResult(session, false, previewError);

        FileStream? verifiedSource;
        try
        {
            verifiedSource = session.SourceKind == VmImportSourceKind.Zip
                ? await OpenVerifiedImportZipAsync(session.ArchiveContext, cancellationToken) : null;
        }
        catch (Exception ex) { return GetImportResult(session, false, ex.Message) with { Failure = ApiFailure.From(ex) }; }
        using var archiveSource = verifiedSource;

        try { await ConfigureImportOptionsAsync(session, options, cancellationToken); }
        catch (Exception ex) { return GetImportResult(session, false, ex.Message) with { Failure = ApiFailure.From(ex) }; }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            session.ImportStarted = true;
            progress?.Report(2);
            if (session.PlacementMode == VmImportPlacementMode.HostDirectories && session.SourceKind != VmImportSourceKind.Zip)
            {
                foreach (string root in new[] { session.TargetConfigurationRoot, session.TargetDiskRoot }
                             .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(path => path.Length))
                    CreateOwnedTargetDirectory(root, session.OwnedCreatedPaths, session.OwnedPathIdentities);
            }
            if (session.SourceKind == VmImportSourceKind.Zip && !session.ArchiveFullyExtracted)
            {
                await ExtractArchiveToTargetStagingAsync(session, archiveSource!, progress, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                VerifyZipSourcePath(session.ArchiveContext!);
                CommitZipStaging(session);
                session.ArchiveFullyExtracted = true;
            }

            cancellationToken.ThrowIfCancellationRequested();
            // The verified archive handle denies writes and deletion through realization.
            if (archiveSource != null) VerifyZipSourcePath(session.ArchiveContext!);
            await CreatePlannedSystemAsync(session, cancellationToken);
            await ImportSnapshotDefinitionsAsync(session, cancellationToken);
            await ApplyImportNetworksAsync(session, cancellationToken);

            if (session.PlacementMode == VmImportPlacementMode.HostDirectories)
            {
                string configRoot = session.TargetConfigurationRoot;
                string diskRoot = session.TargetDiskRoot;
                if (string.IsNullOrWhiteSpace(configRoot) || string.IsNullOrWhiteSpace(diskRoot))
                    throw new InvalidOperationException(SR.VmImport_VmTargetDirectoryNotReady);

                if (session.SourceKind == VmImportSourceKind.Zip && (!Directory.Exists(configRoot) || !Directory.Exists(diskRoot)))
                    throw new DirectoryNotFoundException(SR.VmImport_ZipStagingCommitFailed);

                await MovePlannedDataRootsAsync(session, configRoot, cancellationToken);
                await CopyAndRelinkDisksAsync(session, diskRoot, progress, cancellationToken);
            }
            else
            {
                // ImportSystemDefinition 创建计划虚拟机，后续由 RealizePlannedSystem 完成注册。
                // 导出配置可能仍携带源主机的默认根，RealizePlannedSystem 会据此把配置
                // 写进当前主机默认目录。显式指向本次选择的单 VM 根目录，才能保证
                // 配置、快照与分页文件继续留在来源目录中。
                await MovePlannedDataRootsAsync(
                    session,
                    session.SourceRoot,
                    cancellationToken);
                // 导出配置会保留源主机上的绝对 VHD 路径。即使那个旧路径当前仍存在，
                // “使用现有目录”也必须把计划虚拟机显式改指向用户选择目录内的磁盘，
                // 否则注册成功后会悄悄继续使用源盘，目录本身并不自包含。
                await RelinkPlannedDisksToSourceAsync(session, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(82);
            session.RemovedMissingGroupCount += await VmGroupService.RemoveMissingImportGroupsAsync(
                session.PlannedSystemPath, session.CleanupGuard, cancellationToken);
            await ValidatePlannedSystemAsync(session.PlannedSystemPath, session.CleanupGuard, cancellationToken);

            progress?.Report(88);
            cancellationToken.ThrowIfCancellationRequested();
            if (archiveSource != null) VerifyZipSourcePath(session.ArchiveContext!);
            await InvokeObservedImportMethodAsync(session, "RealizePlannedSystem",
                input => input["PlannedSystem"] = session.PlannedSystemPath,
                "ResultingSystem", "Msvm_ComputerSystem", path =>
                {
                    session.IsRealized = true;
                    session.PlannedSystemPath = string.Empty;
                    session.OwnedCreatedPaths.Clear();
                    session.OwnedPathIdentities.Clear();
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        using var realized = new ManagementObject(path);
                        realized.Get();
                        if (Guid.TryParse(realized["Name"]?.ToString(), out Guid id)) session.PlannedGuid = id;
                    }
                }, CancellationToken.None);
            progress?.Report(100);
            RefreshRetainedImportPaths(session);
            return GetImportResult(session, true);
        }
        catch (Exception ex)
        {
            try
            {
                if (!session.IsRealized) await CleanupFailedImportAsync(session);
                else if (session.OperationStateUnknown) RecordDeferredImportCleanup(session);
                else RefreshRetainedImportPaths(session);
            }
            catch (Exception cleanupError) { session.RecordCleanupFailure(cleanupError); }
            var failure = ApiFailure.From(ex);
            if (session.OperationStateUnknown && failure.Kind != ApiErrorKind.OutcomeUnknown)
                failure = failure with { Kind = ApiErrorKind.OutcomeUnknown };
            return GetImportResult(session, false, ex.Message) with { Failure = failure, ArchiveFailure = (ex as VmImportArchiveException)?.ToFailure() };
        }
    }

    /// <summary>预先检查来源预览和宿主交换机是否可读取。</summary>
    /// <param name="batch">由 PreparePreviewsAsync 返回的批次；使用完成后必须释放。</param>
    /// <param name="cancellationToken">协作取消令牌；默认不请求取消。取消不撤销已完成的主机或文件修改。</param>
    /// <returns>预览或交换机查询结果；正式导入时重新校验目录和 GUID。</returns>
    /// <exception cref="ObjectDisposedException">批次或其中某个会话已请求释放。</exception>
    /// <exception cref="InvalidOperationException">批次或其中某个会话正在使用，不能同时更改准备信息。</exception>
    public static async Task<ApiResponse> PrepareBatchImportAsync(
        VmImportBatchSession batch,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        using var operation = batch.EnterOperation(cancellationToken);
        return await PrepareBatchImportCoreAsync(batch, operation.Token);
    }

    private static async Task<ApiResponse> PrepareBatchImportCoreAsync(
        VmImportBatchSession batch, CancellationToken cancellationToken)
    {
        if (GetPreviewError(batch.VirtualMachines.Select(session => session.Preview)) is string previewError)
            return ApiResponse.Fail(previewError);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await GetAvailableSwitchesAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return ApiResponse.Ok();
        }
        catch (Exception ex)
        {
            return ApiResponse.Fail(ex.Message, -1, ApiErrorSource.None, ex,
                ex is OperationCanceledException ? ApiErrorKind.Cancelled : ApiErrorKind.OperationFailed);
        }
    }
}
