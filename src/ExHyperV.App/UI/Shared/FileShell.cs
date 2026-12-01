using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System;

namespace ExHyperV.App.UI.Shared;

/// <summary>在系统文件资源管理器中定位目标文件或打开所在目录。</summary>
internal static class FileShell
{
    internal static async Task RevealInExplorerAsync(string path, string failureMessage)
    {
        string trimmed = (path ?? "").Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            throw new IOException(failureMessage);

        string fullPath = Path.GetFullPath(trimmed);
        bool isFile = File.Exists(fullPath);
        bool isDir = !isFile && Directory.Exists(fullPath);

        // RunAsAdministrator 或 VM 运行中独占锁定磁盘文件时，explorer.exe /select 比 WinRT StorageFile 更稳定地定位并选中文件。
        if (isFile && !fullPath.Contains('"'))
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{fullPath}\"",
                    UseShellExecute = true
                });
                if (proc != null)
                    return;
            }
            catch
            {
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
            catch
            {
                // 若文件正被独占锁定或跨权限，回退到打开所在目录
            }
        }

        string? dir = isDir ? fullPath : Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            try
            {
                var folder = await StorageFolder.GetFolderFromPathAsync(dir);
                if (await Launcher.LaunchFolderAsync(folder))
                    return;
            }
            catch
            {
                // 提权进程中 WinRT Launcher 可能被拒，改用 explorer.exe 直接打开目录
            }

            string cleanDir = Path.TrimEndingDirectorySeparator(dir);
            if (!cleanDir.Contains('"'))
            {
                string quotedArg = cleanDir.EndsWith('\\') ? $"\"{cleanDir}\\\"" : $"\"{cleanDir}\"";
                try
                {
                    using var dirProc = Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = quotedArg,
                        UseShellExecute = true
                    });
                    if (dirProc != null)
                        return;
                }
                catch
                {
                    // 交由下方统一报错
                }
            }
        }

        throw new IOException(failureMessage);
    }
}
