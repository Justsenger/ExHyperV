using System.Security.AccessControl;
using System.Security.Principal;
using ExHyperV.Server.Hosting;

namespace ExHyperV.Server.Tests;

internal static class TestStorage
{
    private static readonly object Gate = new();

    private static string ResolveBaseRoot()
    {
        using var identity = WindowsIdentity.GetCurrent();
        bool elevated = identity.IsSystem || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        string suffix = elevated ? "test-state-admin" : "test-state-user";
        return Path.Combine(AppContext.BaseDirectory, suffix);
    }

    internal static string CreatePath()
    {
        string baseRoot = ResolveBaseRoot();
        lock (Gate)
        {
            var acl = StateFiles.CreateProtectedDirectoryAcl();
            FileSystemAclExtensions.CreateDirectory(acl, baseRoot);
            new DirectoryInfo(baseRoot).SetAccessControl(acl);
        }
        return Path.Combine(baseRoot, Guid.NewGuid().ToString("N"));
    }

    internal static void Delete(string? directory)
    {
        if (string.IsNullOrEmpty(directory)) return;
        string root = Path.GetFullPath(ResolveBaseRoot()) + Path.DirectorySeparatorChar;
        string target = Path.GetFullPath(directory);
        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(Path.GetFileName(target), "N", out _))
            throw new InvalidOperationException("测试清理路径超出本轮临时目录。");
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
    }
}
