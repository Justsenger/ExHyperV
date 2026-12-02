using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System;

namespace ExHyperV.App.UI.Shared;

/// <summary>在系统文件资源管理器中定位目标文件或打开所在目录。</summary>
internal static class FileShell
{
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
        return OpenDirectoryAsync(dir, failureMessage);
    }

    internal static async Task RevealInExplorerAsync(string path, string failureMessage)
    {
        string fullPath = GetLocalPath(path, failureMessage);
        bool isFile = File.Exists(fullPath);
        bool isDir = !isFile && Directory.Exists(fullPath);

        // RunAsAdministrator 或 VM 运行中独占锁定磁盘文件时，explorer.exe /select 比 WinRT StorageFile 更稳定地定位并选中文件。
        if (isFile)
        {
            try
            {
                if (StartExplorer(fullPath, selectFile: true))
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
        catch
        {
            // 提权进程中 WinRT Launcher 可能被拒，改用 explorer.exe 直接打开目录
        }

        if (!StartExplorer(dir, selectFile: false))
            throw new IOException(failureMessage);
    }
}
