using ExHyperV.App.Diagnostics;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System;

namespace ExHyperV.App.UI.Shared;

/// <summary>在系统文件资源管理器中定位目标文件或打开所在目录。</summary>
internal static class FileShell
{
    private static readonly object ProtectedFolderAclLock = new();

    private static bool IsDefaultProtectedHyperVPath(string fullPath)
    {
        string commonAppData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrWhiteSpace(commonAppData)) return false;

        string protectedRoot = Path.GetFullPath(Path.Combine(commonAppData, "Microsoft", "Windows", "Hyper-V"));
        string relativePath = Path.GetRelativePath(protectedRoot, fullPath);
        return !Path.IsPathRooted(relativePath) &&
               !relativePath.Equals("..", StringComparison.Ordinal) &&
               !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    /// <summary>
    /// 在调用普通权限的资源管理器前，为当前用户补充默认 Hyper-V 受保护目录的读取权限。
    /// </summary>
    internal static void EnsureExplorerCanRead(string directoryPath, string failureMessage)
    {
        if (string.IsNullOrWhiteSpace(directoryPath)) return;
        string fullDir = Path.GetFullPath(directoryPath);
        if (!Directory.Exists(fullDir) || !IsDefaultProtectedHyperVPath(fullDir))
            return;

        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
            SecurityIdentifier? currentUser = identity.User;
            if (currentUser == null)
                throw new IOException(failureMessage);

            lock (ProtectedFolderAclLock)
            {
                var directory = new DirectoryInfo(fullDir);
                DirectorySecurity security = directory.GetAccessControl(AccessControlSections.Access);
                var rules = security.GetAccessRules(
                    includeExplicit: true,
                    includeInherited: true,
                    targetType: typeof(SecurityIdentifier));

                bool alreadyReadable = rules
                    .OfType<FileSystemAccessRule>()
                    .Any(rule =>
                        rule.AccessControlType == AccessControlType.Allow &&
                        currentUser.Equals(rule.IdentityReference) &&
                        (rule.FileSystemRights & FileSystemRights.ReadAndExecute) == FileSystemRights.ReadAndExecute &&
                        (rule.InheritanceFlags & InheritanceFlags.ContainerInherit) != 0);

                if (!alreadyReadable)
                {
                    security.AddAccessRule(new FileSystemAccessRule(
                        currentUser,
                        FileSystemRights.ReadAndExecute,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None,
                        AccessControlType.Allow));
                    directory.SetAccessControl(security);
                }
            }
        }
        catch (IOException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new IOException($"{failureMessage}: {ex.Message}", ex);
        }
    }
    private static string GetLocalPath(string path, string failureMessage)
    {
        string trimmed = (path ?? "").Trim();
        if (trimmed.Length < 3 || !char.IsAsciiLetter(trimmed[0]) ||
            trimmed[1] != ':' || !Path.IsPathFullyQualified(trimmed) ||
            trimmed.IndexOf(':', 2) >= 0 || trimmed.Any(c => c == '"' || c < ' '))
            throw new IOException(failureMessage);

        return Path.GetFullPath(trimmed);
    }

    private static bool StartExplorer(string path, bool selectFile)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!Path.IsPathFullyQualified(windows)) return false;
        var start = new ProcessStartInfo(Path.Combine(windows, "explorer.exe")) { UseShellExecute = false };
        if (selectFile)
            start.Arguments = $"/select,\"{path}\"";
        else if (Path.EndsInDirectorySeparator(path) && Path.GetPathRoot(path) == path)
            start.ArgumentList.Add(path);
        else
            start.Arguments = $"\"{Path.TrimEndingDirectorySeparator(path)}\"";
        using var process = Process.Start(start);
        return process != null;
    }

    internal static Task OpenOrCreateDirectoryAsync(string path, string failureMessage)
    {
        string dir = GetLocalPath(path, failureMessage);
        Directory.CreateDirectory(dir);
        EnsureExplorerCanRead(dir, failureMessage);
        return OpenDirectoryAsync(dir, failureMessage);
    }

    internal static async Task RevealInExplorerAsync(string path, string failureMessage)
    {
        string fullPath = GetLocalPath(path, failureMessage);
        bool isFile = File.Exists(fullPath);
        bool isDir = !isFile && Directory.Exists(fullPath);
        string? targetDir = isDir ? fullPath : Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(targetDir) && Directory.Exists(targetDir))
            EnsureExplorerCanRead(targetDir, failureMessage);

        // RunAsAdministrator 或 VM 运行中独占锁定磁盘文件时，explorer.exe /select 比 WinRT StorageFile 更稳定地定位并选中文件。
        if (isFile)
        {
            try
            {
                if (StartExplorer(fullPath, selectFile: true))
                    return;
            }
            catch (Exception ex)
            {
                AppDiagnostics.Failure("FileShell", "ExplorerSelectionFailed", ex, TraceEventType.Warning);
                // 回退到 WinRT 文件夹定位
            }

            try
            {
                var file = await StorageFile.GetFileFromPathAsync(fullPath);
                var folder = await file.GetParentAsync();
                if (folder != null)
                {
                    var options = new FolderLauncherOptions();
                    options.ItemsToSelect.Add(file);
                    if (await Launcher.LaunchFolderAsync(folder, options))
                        return;
                }
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException) AppDiagnostics.Failure("FileShell", "FileSelectionFailed", ex, TraceEventType.Warning);
                // 若文件正被独占锁定或跨权限，回退到打开所在目录
            }
        }

        string? dir = isDir ? fullPath : Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            await OpenDirectoryAsync(dir, failureMessage);
        else
            throw new IOException(failureMessage);
    }

    private static async Task OpenDirectoryAsync(string dir, string failureMessage)
    {
        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(dir);
            if (await Launcher.LaunchFolderAsync(folder))
                return;
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) AppDiagnostics.Failure("FileShell", "FolderLaunchFailed", ex, TraceEventType.Warning);
            // 提权进程中 WinRT Launcher 可能被拒，改用 explorer.exe 直接打开目录
        }

        if (!StartExplorer(dir, selectFile: false))
            throw new IOException(failureMessage);
    }
}
