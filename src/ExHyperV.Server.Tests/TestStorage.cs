using System.Security.AccessControl;
using ExHyperV.Server.Hosting;

namespace ExHyperV.Server.Tests;

internal static class TestStorage
{
    private static readonly object Gate = new();

    internal static string CreatePath()
    {
        string baseRoot = Path.Combine(AppContext.BaseDirectory, "test-state");
        lock (Gate)
        {
            var acl = StateFiles.CreateProtectedDirectoryAcl();
            FileSystemAclExtensions.CreateDirectory(acl, baseRoot);
            new DirectoryInfo(baseRoot).SetAccessControl(acl);
        }
        return Path.Combine(baseRoot, Guid.NewGuid().ToString("N"));
    }

    internal static void Delete(string directory)
    {
        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "test-state")) + Path.DirectorySeparatorChar;
        string target = Path.GetFullPath(directory);
        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(Path.GetFileName(target), "N", out _))
            throw new InvalidOperationException("测试清理路径超出本轮临时目录。");
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
    }
}
