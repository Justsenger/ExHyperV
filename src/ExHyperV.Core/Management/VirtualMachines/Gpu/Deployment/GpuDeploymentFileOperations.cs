using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using ExHyperV.Tools;

namespace ExHyperV.Services;

// 每次离线部署独享；不在服务实例或进程之间缓存来宾目录权限。
internal sealed class GpuDeploymentFileOperations(GuestVolumeFiles volume, Action<string> reportWarning, GpuDriverStoreUpdate? update = null)
{
    private readonly HashSet<string> preparedDirectories = new(StringComparer.OrdinalIgnoreCase);

    internal void PrepareDirectory(string directory)
    {
        string fullPath = Path.GetFullPath(directory);
        using var parents = volume.PinDirectory(fullPath);
        lock (preparedDirectories)
        {
            if (preparedDirectories.Contains(fullPath)) return;

            bool ownershipSucceeded = false;
            bool accessSucceeded = false;
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

            try
            {
                TemporaryPrivileges.Run(["SeTakeOwnershipPrivilege", "SeRestorePrivilege"], () =>
                {
                    var dirInfo = new DirectoryInfo(fullPath);
                    var ownerSecurity = new DirectorySecurity();
                    ownerSecurity.SetOwner(admins);
                    dirInfo.SetAccessControl(ownerSecurity);
                    return true;
                });
                ownershipSucceeded = true;
            }
            catch (Exception error)
            {
                Warn("GuestFileOwnerUpdateFailed", error, $"[GPU Permissions] {fullPath}: Owner update failed: {error.Message}");
            }

            try
            {
                TemporaryPrivileges.Run(["SeTakeOwnershipPrivilege", "SeRestorePrivilege"], () =>
                {
                    var dirInfo = new DirectoryInfo(fullPath);
                    DirectorySecurity acl = dirInfo.GetAccessControl(AccessControlSections.Access);
                    acl.AddAccessRule(new FileSystemAccessRule(
                        admins,
                        FileSystemRights.FullControl,
                        InheritanceFlags.None,
                        PropagationFlags.None,
                        AccessControlType.Allow));
                    dirInfo.SetAccessControl(acl);
                    return true;
                });
                accessSucceeded = true;
            }
            catch (Exception error)
            {
                Warn("GuestFileAclUpdateFailed", error, $"[GPU Permissions] {fullPath}: ACL grant failed: {error.Message}");
            }

            if (ownershipSucceeded && accessSucceeded)
                preparedDirectories.Add(fullPath);
        }
    }

    internal void ReplaceWithLink(string linkPath, string guestTarget, bool replaceExisting)
    {
        using var parents = volume.PinDirectory(Path.GetDirectoryName(linkPath)!);
        string? backupPath = null;
        string? identity = null;
        if (replaceExisting)
        {
            backupPath = $"{linkPath}.exhyperv-backup-{Guid.NewGuid():N}";
            // 在已固定且无重解析点的来宾父目录中按句柄暂存备份（兼容硬链接与已确认旧链接），失败时按同一身份移回。
            identity = volume.StageExistingLeafForReplacement(linkPath, backupPath);
        }

        try
        {
            // guestTarget 是来宾盘内的绝对路径，不解析成宿主挂载路径。
            File.CreateSymbolicLink(linkPath, guestTarget);
        }
        catch (Exception createError)
        {
            if (backupPath != null)
            {
                try { volume.RestoreStagedLeaf(backupPath, linkPath, identity!); }
                catch (Exception restoreError)
                {
                    // 目标若被其他操作占用，不删除它，保留备份并报告恢复位置。
                    throw new AggregateException(
                        $"Unable to create link {linkPath}. Rollback failed. Backup retained at {backupPath}.",
                        createError, restoreError);
                }
            }
            throw;
        }

        if (update != null)
        {
            update.TrackFile(linkPath, backupPath, identity);
            return;
        }

        if (backupPath is not null)
        {
            try
            {
                volume.DeleteStagedLeaf(backupPath, identity!);
            }
            catch (Exception error)
            {
                Warn("GuestLinkBackupCleanupFailed", error, $"[GPU Link] Link created, but backup cleanup failed for {backupPath}: {error.Message}");
            }
        }
    }

    internal void ReplaceWithCopy(string sourcePath, string destinationPath, bool replaceExisting, bool readOnly = true)
    {
        string fullSource = Path.GetFullPath(sourcePath);
        string fullDestination = Path.GetFullPath(destinationPath);
        if (string.Equals(fullSource, fullDestination, StringComparison.OrdinalIgnoreCase))
            throw new GuestVolumeBoundaryException(SR.Gpu_SourceFileSelfOverwriteRefused(destinationPath));

        using var parents = volume.PinDirectory(Path.GetDirectoryName(fullDestination)!);
        if (replaceExisting && update != null && File.Exists(fullDestination) &&
            (File.GetAttributes(fullDestination) & FileAttributes.ReparsePoint) == 0 &&
            volume.MatchesSource(fullSource, fullDestination, requireSingleLink: true, requireReadOnly: readOnly)) return;
        string? backupPath = null;
        string? identity = null;
        if (replaceExisting)
        {
            backupPath = $"{fullDestination}.exhyperv-backup-{Guid.NewGuid():N}";
            // 在已固定且无重解析点的来宾父目录中按句柄暂存备份（兼容硬链接与已确认旧链接），失败时按同一身份移回。
            identity = volume.StageExistingLeafForReplacement(fullDestination, backupPath);
        }

        try
        {
            // 保留源时间戳并设为只读独立文件（Links == 1）：既避免 dxgkrnl!DxgkpPopulateFile 经由符号链接穿透删除
            // HostDriverStore 源文件，又防止 Intel MFX 垫片及多卡胜出者在开机时被 dxgkrnl 覆盖。
            volume.CopyFile(fullSource, fullDestination, readOnly, preserveTimestamps: true);
        }
        catch (Exception createError)
        {
            if (!GuestVolumeBoundaryException.IsBoundaryFailure(createError))
            {
                try { volume.DeleteFileIfExists(fullDestination); }
                catch (Exception cleanupError)
                {
                    Warn("GuestCopyPartialCleanupFailed", cleanupError, $"[GPU Copy] Partial target cleanup failed for {fullDestination}: {cleanupError.Message}");
                }
            }

            if (backupPath != null)
            {
                try { volume.RestoreStagedLeaf(backupPath, fullDestination, identity!); }
                catch (Exception restoreError)
                {
                    // 目标若被其他操作占用，不删除它，保留备份并报告恢复位置。
                    throw new AggregateException(
                        $"Unable to copy promoted file {fullDestination}. Rollback failed. Backup retained at {backupPath}.",
                        createError, restoreError);
                }
            }
            throw;
        }

        if (update != null)
        {
            update.TrackFile(fullDestination, backupPath, identity);
            return;
        }

        if (backupPath is not null)
        {
            try
            {
                volume.DeleteStagedLeaf(backupPath, identity!);
            }
            catch (Exception error)
            {
                Warn("GuestCopyBackupCleanupFailed", error, $"[GPU Copy] File copied, but backup cleanup failed for {backupPath}: {error.Message}");
            }
        }
    }

    private void Warn(string eventName, Exception error, string message)
    {
        CoreDiagnostics.Report(eventName, error: error);
        try { reportWarning(message); }
        catch (Exception diagnosticError) { CoreDiagnostics.Report("WarningObserverFailed", error: diagnosticError); }
    }
}
